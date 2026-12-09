using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Performs journaled promotion of the database, encrypted document
/// artifacts and protected key components from a validated restore candidate.
/// </summary>
/// <remarks>
/// The requested and previous-state candidates remain unchanged throughout
/// promotion. The previous canonical document directory is preserved in
/// the operation workspace before the incoming candidate is installed.
///
/// The implementation resumes operations from their last durable journal
/// phase. Filesystem operations that may have completed immediately before
/// process termination are reconciled against the validated candidate
/// manifests before the journal advances.
///
/// This component does not acquire whole-vault maintenance ownership.
/// Its caller must hold the exclusive maintenance lease for the complete
/// promotion and subsequent verification or rollback.
/// </remarks>
internal sealed class VaultRestoreComponentPromotionCoordinator
{
    private readonly VaultRestoreJournalStore _journalStore;
    private readonly VaultRestoreOperationPathResolver _pathResolver;
    private readonly IVaultRestoreCheckpoint _checkpoint;

    /// <summary>
    /// Initializes the component promotion coordinator.
    /// </summary>
    /// <param name="journalStore">
    /// Persists and validates durable restore phases.
    /// </param>
    /// <param name="pathResolver">
    /// Resolves the filesystem paths associated with the restore journal.
    /// </param>
    public VaultRestoreComponentPromotionCoordinator(
        VaultRestoreJournalStore journalStore,
        VaultRestoreOperationPathResolver pathResolver)
        : this(
            journalStore,
            pathResolver,
            new NoOpVaultRestoreCheckpoint())
    {
    }

    /// <summary>
    /// Initializes the promotion coordinator with its checkpoint observer.
    /// </summary>
    /// <param name="journalStore">Persists durable restore phases.</param>
    /// <param name="pathResolver">Resolves restore operation paths.</param>
    /// <param name="checkpoint">Observes deterministic restore boundaries.</param>
    public VaultRestoreComponentPromotionCoordinator(
        VaultRestoreJournalStore journalStore,
        VaultRestoreOperationPathResolver pathResolver,
        IVaultRestoreCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(journalStore);
        ArgumentNullException.ThrowIfNull(pathResolver);
        ArgumentNullException.ThrowIfNull(checkpoint);

        _journalStore = journalStore;
        _pathResolver = pathResolver;
        _checkpoint = checkpoint;
    }

    /// <summary>
    /// Promotes the requested candidate's components in journaled order.
    /// The method can resume from an interrupted forward-promotion phase.
    /// </summary>
    /// <param name="journal">
    /// The current persisted restore journal.
    /// </param>
    /// <param name="requestedCandidate">
    /// The fully staged and validated requested candidate.
    /// </param>
    /// <param name="previousCandidate">
    /// The fully staged and validated previous-state candidate.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel work at safe operation boundaries.
    /// </param>
    /// <returns>
    /// The latest durable journal state. Successful component promotion
    /// returns with the phase <see cref="VaultRestoreJournalPhase.DatabaseKeyPromoted"/>.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// A candidate, manifest, canonical component or operation path
    /// does not satisfy the restore contract.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The supplied journal is stale, belongs to another operation,
    /// or is outside the forward-promotion state machine.
    /// </exception>
    /// <exception cref="IOException">
    /// A required filesystem operation fails.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation is requested before a supported publication boundary.
    /// </exception>
    internal async Task<VaultRestoreJournal> PromoteAsync(
        VaultRestoreJournal journal,
        VaultRestoreCandidate requestedCandidate,
        VaultRestoreCandidate previousCandidate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(requestedCandidate);
        ArgumentNullException.ThrowIfNull(previousCandidate);

        cancellationToken.ThrowIfCancellationRequested();

        journal.Validate();

        if (!string.Equals(
            journal.RequestedCandidateDatabaseSha256,
            requestedCandidate.DatabaseSha256,
            StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(
            journal.PreviousCandidateDatabaseSha256,
            previousCandidate.DatabaseSha256,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The restore candidates do not match the database fingerprints recorded in the journal.");
        }

        VaultRestoreOperationPaths paths =
            _pathResolver.Resolve(journal);

        // Candidate identity and content validation precede any canonical
        // filesystem modification.
        await ValidateCandidateAsync(
            requestedCandidate,
            paths.RequestedCandidateDirectory,
            journal.RequestedBackupId,
            journal.VaultIdentity,
            cancellationToken).ConfigureAwait(false);

        await ValidateCandidateAsync(
            previousCandidate,
            paths.PreviousCandidateDirectory,
            journal.PreviousBackupId,
            journal.VaultIdentity,
            cancellationToken).ConfigureAwait(false);

        VaultRestoreJournal? persistedJournal =
            await _journalStore.ReadAsync(
                cancellationToken).ConfigureAwait(false);

        if (persistedJournal != journal)
        {
            throw new InvalidOperationException(
                "The persisted restore journal does not match the expected promotion state.");
        }

        ValidateForwardPromotionPhase(
            journal.Phase);

        // Prepared and PromotionStarted both precede database replacement.
        // Recheck the complete previous canonical state before continuing.
        // This also makes recovery from a crash immediately after writing
        // PromotionStarted repeat the same safe preflight.
        if (journal.Phase is
            VaultRestoreJournalPhase.Prepared or
            VaultRestoreJournalPhase.PromotionStarted)
        {
            await ValidateCanonicalPreviousStateAsync(
                paths,
                previousCandidate,
                journal.CanonicalDatabaseSha256,
                cancellationToken).ConfigureAwait(false);
        }

        VaultRestoreJournal currentJournal =
            journal;

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.DatabaseKeyPromoted)
        {
            return currentJournal;
        }

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.Prepared)
        {
            currentJournal =
                await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.PromotionStarted,
                    cancellationToken).ConfigureAwait(false);
        }

        EnsureOperationDirectory(
            paths);

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.PromotionStarted)
        {
            EnsureNoSqliteSidecars(
                paths.CanonicalDatabasePath);

            currentJournal =
                await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.DatabasePromotionStarted,
                    cancellationToken).ConfigureAwait(false);
        }

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.DatabasePromotionStarted)
        {
            await ValidateDatabasePromotionBoundaryAsync(
                paths.CanonicalDatabasePath,
                journal.CanonicalDatabaseSha256,
                journal.RequestedCandidateDatabaseSha256,
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            // The operation is idempotent. If the atomic replacement
            // succeeded immediately before a process termination, repeat
            // it using the same validated candidate source.
            await VaultRestoreFilePromoter.PromoteFileAsync(
                requestedCandidate.DatabasePath,
                paths.CanonicalDatabasePath,
                paths.DatabaseTemporaryFilePath,
                cancellationToken).ConfigureAwait(false);

            await _checkpoint.ReachAsync(
                new VaultRestoreCheckpoint(
                    VaultRestoreCheckpointKind.DatabasePromotionCompletedBeforeJournalAdvance),
                cancellationToken).ConfigureAwait(false);

            currentJournal =
                await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.DatabasePromoted,
                    cancellationToken).ConfigureAwait(false);
        }

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.DatabasePromoted)
        {
            currentJournal =
                await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.DocumentsPromotionStarted,
                    cancellationToken).ConfigureAwait(false);
        }

        if (currentJournal.Phase is
            VaultRestoreJournalPhase.DocumentsPromotionStarted or
            VaultRestoreJournalPhase.PreviousDocumentsPreserved)
        {
            currentJournal =
                await CompleteDocumentsPromotionAsync(
                    currentJournal,
                    paths,
                    requestedCandidate,
                    previousCandidate,
                    cancellationToken).ConfigureAwait(false);
        }

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.DocumentsPromoted)
        {
            currentJournal =
                await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.DocumentKeyPromotionStarted,
                    cancellationToken).ConfigureAwait(false);
        }

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.DocumentKeyPromotionStarted)
        {
            await ValidateProtectedKeyPromotionBoundaryAsync(
                paths.CanonicalDocumentKeyPath,
                previousCandidate.Manifest,
                requestedCandidate.Manifest,
                VaultBackupComponentKind.DocumentEncryptionKeyRecovery,
                cancellationToken).ConfigureAwait(false);

            await VaultRestoreFilePromoter.PromoteFileAsync(
                Path.Combine(
                    requestedCandidate.SecurityDirectory,
                    "master.key"),
                paths.CanonicalDocumentKeyPath,
                paths.DocumentKeyTemporaryFilePath,
                cancellationToken).ConfigureAwait(false);

            await _checkpoint.ReachAsync(
                new VaultRestoreCheckpoint(
                    VaultRestoreCheckpointKind.DocumentEncryptionKeyPromotedBeforeJournalAdvance),
                cancellationToken).ConfigureAwait(false);

            currentJournal =
                await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.DocumentKeyPromoted,
                    cancellationToken).ConfigureAwait(false);
        }

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.DocumentKeyPromoted)
        {
            currentJournal =
                await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.DatabaseKeyPromotionStarted,
                    cancellationToken).ConfigureAwait(false);
        }

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.DatabaseKeyPromotionStarted)
        {

            await ValidateProtectedKeyPromotionBoundaryAsync(
                paths.CanonicalDatabaseKeyPath,
                previousCandidate.Manifest,
                requestedCandidate.Manifest,
                VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,
                cancellationToken).ConfigureAwait(false);

            await VaultRestoreFilePromoter.PromoteFileAsync(
                Path.Combine(
                    requestedCandidate.SecurityDirectory,
                    "database.key"),
                paths.CanonicalDatabaseKeyPath,
                paths.DatabaseKeyTemporaryFilePath,
                cancellationToken).ConfigureAwait(false);

            await _checkpoint.ReachAsync(
                new VaultRestoreCheckpoint(
                    VaultRestoreCheckpointKind.DatabaseEncryptionKeyPromotedBeforeJournalAdvance),
                cancellationToken).ConfigureAwait(false);

            currentJournal =
                await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.DatabaseKeyPromoted,
                    cancellationToken).ConfigureAwait(false);
        }

        if (currentJournal.Phase !=
            VaultRestoreJournalPhase.DatabaseKeyPromoted)
        {
            throw new InvalidOperationException(
                $"Component promotion stopped at the unsupported phase '{currentJournal.Phase}'.");
        }

        return currentJournal;
    }

    /// <summary>
    /// Completes or resumes the document-directory authority transition.
    /// </summary>
    private async Task<VaultRestoreJournal> CompleteDocumentsPromotionAsync(
        VaultRestoreJournal currentJournal,
        VaultRestoreOperationPaths paths,
        VaultRestoreCandidate requestedCandidate,
        VaultRestoreCandidate previousCandidate,
        CancellationToken cancellationToken)
    {
        bool previousDirectoryExists =
            DirectoryEntryExists(
                paths.PreviousDocumentsDirectory);

        bool canonicalDirectoryExists =
            DirectoryEntryExists(
                paths.CanonicalDocumentsDirectory);

        bool incomingDirectoryExists =
            DirectoryEntryExists(
                paths.IncomingDocumentsDirectory);

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.DocumentsPromotionStarted)
        {
            if (previousDirectoryExists)
            {
                // A process may have terminated after moving the original
                // canonical directory but before recording the next phase.
                if (!await DirectoryMatchesManifestAsync(
                        paths.PreviousDocumentsDirectory,
                        previousCandidate.Manifest,
                        canonicalDocumentFileNames: true,
                        cancellationToken: cancellationToken).ConfigureAwait(false))
                {
                    throw new InvalidDataException(
                        "The preserved previous document directory does not match its rollback candidate.");
                }

                if (canonicalDirectoryExists)
                {
                    bool candidateAlreadyInstalled =
                        await DirectoryMatchesManifestAsync(
                            paths.CanonicalDocumentsDirectory,
                            requestedCandidate.Manifest,
                            canonicalDocumentFileNames: true,
                            cancellationToken: cancellationToken).ConfigureAwait(false);

                    if (!candidateAlreadyInstalled ||
                        incomingDirectoryExists)
                    {
                        throw new InvalidDataException(
                            "The canonical document directory is inconsistent with the recorded promotion boundary.");
                    }

                    // Both directory moves completed, but the journal had
                    // not yet recorded either completion.
                    currentJournal =
                        await AdvanceAsync(
                            currentJournal,
                            VaultRestoreJournalPhase.PreviousDocumentsPreserved,
                            cancellationToken).ConfigureAwait(false);

                    return await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.DocumentsPromoted,
                        cancellationToken).ConfigureAwait(false);
                }

                await EnsureIncomingDirectoryAsync(
                    requestedCandidate,
                    paths.IncomingDocumentsDirectory,
                    cancellationToken).ConfigureAwait(false);

                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.PreviousDocumentsPreserved,
                        cancellationToken).ConfigureAwait(false);

                VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                    paths.IncomingDocumentsDirectory,
                    paths.CanonicalDocumentsDirectory);
                await _checkpoint.ReachAsync(
                    new VaultRestoreCheckpoint(
                        VaultRestoreCheckpointKind.RequestedDocumentsInstalledBeforeJournalAdvance),
                    cancellationToken).ConfigureAwait(false);

                await EnsureDirectoryMatchesManifestAsync(
                    paths.CanonicalDocumentsDirectory,
                    requestedCandidate.Manifest,
                    canonicalDocumentFileNames: true,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                return await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.DocumentsPromoted,
                    cancellationToken).ConfigureAwait(false);
            }

            // The previous directory has not yet been moved. The current
            // canonical directory must still be the independently validated
            // previous state before it can be preserved.
            if (!canonicalDirectoryExists ||
                !await DirectoryMatchesManifestAsync(
                    paths.CanonicalDocumentsDirectory,
                    previousCandidate.Manifest,
                    canonicalDocumentFileNames: true,
                    cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidDataException(
                    "The canonical document directory does not match the validated previous vault state.");
            }

            await EnsureIncomingDirectoryAsync(
                requestedCandidate,
                paths.IncomingDocumentsDirectory,
                cancellationToken).ConfigureAwait(false);

            VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                paths.CanonicalDocumentsDirectory,
                paths.PreviousDocumentsDirectory);

            await _checkpoint.ReachAsync(
                new VaultRestoreCheckpoint(
                    VaultRestoreCheckpointKind.PreviousDocumentsMovedBeforeJournalAdvance),
                cancellationToken).ConfigureAwait(false);

            await EnsureDirectoryMatchesManifestAsync(
                paths.PreviousDocumentsDirectory,
                previousCandidate.Manifest,
                canonicalDocumentFileNames: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            currentJournal =
                await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.PreviousDocumentsPreserved,
                    cancellationToken).ConfigureAwait(false);
        }

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.PreviousDocumentsPreserved)
        {
            if (!DirectoryEntryExists(
                    paths.PreviousDocumentsDirectory) ||
                !await DirectoryMatchesManifestAsync(
                    paths.PreviousDocumentsDirectory,
                    previousCandidate.Manifest,
                    canonicalDocumentFileNames: true,
                    cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidDataException(
                    "The previous document directory is not safely preserved.");
            }

            bool canonicalDirectoryNowExists =
                DirectoryEntryExists(
                    paths.CanonicalDocumentsDirectory);

            bool incomingDirectoryNowExists =
                DirectoryEntryExists(
                    paths.IncomingDocumentsDirectory);

            if (canonicalDirectoryNowExists)
            {
                bool candidateAlreadyInstalled =
                    await DirectoryMatchesManifestAsync(
                        paths.CanonicalDocumentsDirectory,
                        requestedCandidate.Manifest,
                        canonicalDocumentFileNames: true,
                        cancellationToken: cancellationToken).ConfigureAwait(false);

                if (!candidateAlreadyInstalled ||
                    incomingDirectoryNowExists)
                {
                    throw new InvalidDataException(
                        "The canonical document directory is inconsistent with the PreviousDocumentsPreserved phase.");
                }

                // The incoming-directory rename completed immediately before
                // termination. The canonical inventory proves the transition.
                return await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.DocumentsPromoted,
                    cancellationToken).ConfigureAwait(false);
            }

            await EnsureIncomingDirectoryAsync(
                requestedCandidate,
                paths.IncomingDocumentsDirectory,
                cancellationToken).ConfigureAwait(false);

            VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                paths.IncomingDocumentsDirectory,
                paths.CanonicalDocumentsDirectory);
            await _checkpoint.ReachAsync(
                new VaultRestoreCheckpoint(
                    VaultRestoreCheckpointKind.RequestedDocumentsInstalledBeforeJournalAdvance),
                cancellationToken).ConfigureAwait(false);

            await EnsureDirectoryMatchesManifestAsync(
                paths.CanonicalDocumentsDirectory,
                requestedCandidate.Manifest,
                canonicalDocumentFileNames: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return await AdvanceAsync(
                currentJournal,
                VaultRestoreJournalPhase.DocumentsPromoted,
                cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            "The document promotion helper received an unsupported journal phase.");
    }

    /// <summary>
    /// Ensures that the operation-owned incoming directory contains the
    /// exact candidate document inventory in canonical filename format.
    /// Known partial copies left by process termination are safely removed
    /// and recreated.
    /// </summary>
    private static async Task EnsureIncomingDirectoryAsync(
        VaultRestoreCandidate requestedCandidate,
        string incomingDirectory,
        CancellationToken cancellationToken)
    {
        if (DirectoryEntryExists(incomingDirectory))
        {
            if (await DirectoryMatchesManifestAsync(
                    incomingDirectory,
                    requestedCandidate.Manifest,
                    canonicalDocumentFileNames: true,
                    cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            // A copy may have been interrupted before process termination.
            // Remove only regular files whose names belong to the expected
            // candidate inventory. Unknown entries are preserved and rejected.
            DeleteKnownPartialIncomingDirectory(
                incomingDirectory,
                requestedCandidate.Manifest);
        }

        await VaultRestoreDocumentDirectoryPromoter.CopyCandidateDirectoryToCanonicalAsync(
            requestedCandidate.DocumentsDirectory,
            incomingDirectory,
            requestedCandidate.Manifest,
            cancellationToken).ConfigureAwait(false);

        await EnsureDirectoryMatchesManifestAsync(
            incomingDirectory,
            requestedCandidate.Manifest,
            canonicalDocumentFileNames: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a partial incoming directory without recursively removing
    /// unknown entries or following reparse points.
    /// </summary>
    private static void DeleteKnownPartialIncomingDirectory(
        string incomingDirectory,
        VaultBackupManifest manifest)
    {
        EnsurePhysicalDirectory(
            incomingDirectory);

        Dictionary<string, VaultBackupComponentDescriptor> candidateDescriptors =
            GetExpectedDocumentDescriptors(
                manifest,
                canonicalDocumentFileNames: false);

        var expectedNames =
            new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

        foreach (KeyValuePair<string, VaultBackupComponentDescriptor> entry
                 in candidateDescriptors)
        {
            // Accept the backup-candidate filename.
            expectedNames.Add(entry.Key);

            // Also accept the canonical filename in case the interrupted
            // copy had already created some converted destination files.
            Guid documentId =
                entry.Value.DocumentId
                ?? throw new InvalidDataException(
                    "A document artifact descriptor has no document identity.");

            expectedNames.Add(
                $"{documentId:D}.dvault");
        }

        foreach (string entryPath in Directory.EnumerateFileSystemEntries(
                     incomingDirectory))
        {
            FileAttributes attributes =
                File.GetAttributes(entryPath);

            string entryName =
                Path.GetFileName(entryPath);

            if ((attributes & FileAttributes.Directory) != 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0 ||
                !expectedNames.Contains(entryName))
            {
                throw new InvalidDataException(
                    "The partial incoming directory contains an unexpected filesystem entry.");
            }

            File.Delete(entryPath);
        }

        // Non-recursive deletion leaves the directory intact if an
        // unexpected entry appears before removal.
        Directory.Delete(
            incomingDirectory,
            recursive: false);
    }

    /// <summary>
    /// Validates a candidate's identity, directory layout, database file,
    /// protected-key components and complete document-artifact inventory.
    /// </summary>
    private static async Task ValidateCandidateAsync(
        VaultRestoreCandidate candidate,
        string expectedCandidateDirectory,
        Guid expectedBackupId,
        string expectedVaultIdentity,
        CancellationToken cancellationToken)
    {
        if (candidate.Manifest.BackupId != expectedBackupId)
        {
            throw new InvalidDataException(
                "A restore candidate does not match the backup identity in the journal.");
        }

        if (!string.Equals(
                candidate.Manifest.VaultIdentity,
                expectedVaultIdentity,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A restore candidate belongs to a different logical vault identity.");
        }

        string candidateDirectory =
            Path.GetFullPath(
                candidate.CandidateDirectory);

        string expectedDirectory =
            Path.GetFullPath(
                expectedCandidateDirectory);

        if (!string.Equals(
                candidateDirectory,
                expectedDirectory,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A restore candidate does not reside in its journal-derived staging directory.");
        }

        EnsurePhysicalDirectory(candidateDirectory);
        EnsurePhysicalDirectory(
            Path.Combine(candidateDirectory, "Database"));
        EnsurePhysicalDirectory(candidate.DocumentsDirectory);
        EnsurePhysicalDirectory(candidate.SecurityDirectory);

        EnsureRegularFile(
            candidate.DatabasePath);

        EnsureDirectoryContainsOnlyRegularFiles(
            Path.GetDirectoryName(candidate.DatabasePath)!,
            ["DeskVault.db"]);

        EnsureDirectoryContainsOnlyRegularFiles(
            candidate.SecurityDirectory,
            ["master.key", "database.key"]);

        VaultBackupComponentDescriptor databaseDescriptor =
            GetSingleComponentDescriptor(
                candidate.Manifest,
                VaultBackupComponentKind.DatabaseSnapshot);

        if (!string.Equals(
                databaseDescriptor.RelativePath,
                VaultBackupComponentPaths.DatabaseSnapshot,
                StringComparison.Ordinal) ||
            databaseDescriptor.SizeBytes <= 0 ||
            !VaultRestoreDatabaseFingerprint.IsValidSha256(
                databaseDescriptor.Sha256))
        {
            throw new InvalidDataException(
                "A candidate database descriptor is invalid.");
        }

        // The backup manifest digest describes the original snapshot and cannot
        // validate a migrated candidate database. Compare the current candidate
        // bytes with the post-migration fingerprint captured by the stager.
        string actualDatabaseSha256 =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                candidate.DatabasePath,
                cancellationToken).ConfigureAwait(false);

        if (!string.Equals(
                actualDatabaseSha256,
                candidate.DatabaseSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A candidate database changed after staging and validation.");
        }

        VaultBackupComponentDescriptor documentKeyDescriptor =
            GetSingleComponentDescriptor(
                candidate.Manifest,
                VaultBackupComponentKind.DocumentEncryptionKeyRecovery);

        VaultBackupComponentDescriptor databaseKeyDescriptor =
            GetSingleComponentDescriptor(
                candidate.Manifest,
                VaultBackupComponentKind.DatabaseEncryptionKeyRecovery);

        await VerifyFileMatchesDescriptorAsync(
            Path.Combine(candidate.SecurityDirectory, "master.key"),
            documentKeyDescriptor,
            cancellationToken).ConfigureAwait(false);

        await VerifyFileMatchesDescriptorAsync(
            Path.Combine(candidate.SecurityDirectory, "database.key"),
            databaseKeyDescriptor,
            cancellationToken).ConfigureAwait(false);

        await EnsureDirectoryMatchesManifestAsync(
            candidate.DocumentsDirectory,
            candidate.Manifest,
            canonicalDocumentFileNames: false,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies that the complete canonical vault still represents the
    /// independently staged previous state before forward promotion begins.
    /// </summary>
    private static async Task ValidateCanonicalPreviousStateAsync(
        VaultRestoreOperationPaths paths,
        VaultRestoreCandidate previousCandidate,
        string expectedCanonicalDatabaseSha256,
        CancellationToken cancellationToken)
    {
        // Verify the exact canonical database bytes captured around
        // previous-state backup creation.
        string actualDatabaseSha256 =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                paths.CanonicalDatabasePath,
                cancellationToken).ConfigureAwait(false);

        if (!string.Equals(
                actualDatabaseSha256,
                expectedCanonicalDatabaseSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The canonical database no longer matches the database fingerprint recorded for the previous vault state.");
        }

        // Verify the complete encrypted document inventory.
        await EnsureDirectoryMatchesManifestAsync(
            paths.CanonicalDocumentsDirectory,
            previousCandidate.Manifest,
            canonicalDocumentFileNames: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        EnsurePhysicalDirectory(
            Path.GetDirectoryName(paths.CanonicalDocumentKeyPath)!);

        EnsurePhysicalDirectory(
            Path.GetDirectoryName(paths.CanonicalDatabaseKeyPath)!);

        VaultBackupComponentDescriptor documentKeyDescriptor =
            GetSingleComponentDescriptor(
                previousCandidate.Manifest,
                VaultBackupComponentKind.DocumentEncryptionKeyRecovery);

        VaultBackupComponentDescriptor databaseKeyDescriptor =
            GetSingleComponentDescriptor(
                previousCandidate.Manifest,
                VaultBackupComponentKind.DatabaseEncryptionKeyRecovery);

        // Verify both canonical protected keys against the previous backup.
        await VerifyFileMatchesDescriptorAsync(
            paths.CanonicalDocumentKeyPath,
            documentKeyDescriptor,
            cancellationToken).ConfigureAwait(false);

        await VerifyFileMatchesDescriptorAsync(
            paths.CanonicalDatabaseKeyPath,
            databaseKeyDescriptor,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies that the canonical database is either still in its original
    /// state or has already been replaced by the requested candidate.
    /// </summary>
    private static async Task ValidateDatabasePromotionBoundaryAsync(
        string canonicalDatabasePath,
        string previousDatabaseSha256,
        string requestedDatabaseSha256,
        CancellationToken cancellationToken)
    {
        string actualDatabaseSha256 =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                canonicalDatabasePath,
                cancellationToken).ConfigureAwait(false);

        bool matchesPreviousState =
            string.Equals(
                actualDatabaseSha256,
                previousDatabaseSha256,
                StringComparison.OrdinalIgnoreCase);

        bool matchesRequestedState =
            string.Equals(
                actualDatabaseSha256,
                requestedDatabaseSha256,
                StringComparison.OrdinalIgnoreCase);

        if (!matchesPreviousState && !matchesRequestedState)
        {
            throw new InvalidDataException(
                "The canonical database matches neither the previous state nor the requested candidate at the database promotion boundary.");
        }
    }

    /// <summary>
    /// Verifies that a canonical protected key contains either the previous
    /// key artifact or the requested key artifact. This supports recovery
    /// when an atomic replacement completed immediately before termination.
    /// </summary>
    private static async Task ValidateProtectedKeyPromotionBoundaryAsync(
        string canonicalKeyPath,
        VaultBackupManifest previousManifest,
        VaultBackupManifest requestedManifest,
        VaultBackupComponentKind componentKind,
        CancellationToken cancellationToken)
    {
        EnsurePhysicalDirectory(
            Path.GetDirectoryName(canonicalKeyPath)!);

        VaultBackupComponentDescriptor previousDescriptor =
            GetSingleComponentDescriptor(
                previousManifest,
                componentKind);

        VaultBackupComponentDescriptor requestedDescriptor =
            GetSingleComponentDescriptor(
                requestedManifest,
                componentKind);

        bool matchesPrevious =
            await FileMatchesDescriptorAsync(
                canonicalKeyPath,
                previousDescriptor,
                cancellationToken).ConfigureAwait(false);

        if (matchesPrevious)
        {
            return;
        }

        bool matchesRequested =
            await FileMatchesDescriptorAsync(
                canonicalKeyPath,
                requestedDescriptor,
                cancellationToken).ConfigureAwait(false);

        if (!matchesRequested)
        {
            throw new InvalidDataException(
                $"The canonical protected key does not match either expected '{componentKind}' state.");
        }
    }

    /// <summary>
    /// Verifies that a document directory contains exactly the files
    /// declared by the supplied manifest and that every file matches
    /// its size and SHA-256 descriptor.
    /// </summary>
    private static async Task<bool> DirectoryMatchesManifestAsync(
        string directoryPath,
        VaultBackupManifest manifest,
        bool canonicalDocumentFileNames,
        CancellationToken cancellationToken)
    {
        if (!DirectoryEntryExists(directoryPath))
        {
            return false;
        }

        EnsurePhysicalDirectory(directoryPath);

        Dictionary<string, VaultBackupComponentDescriptor> expected =
            GetExpectedDocumentDescriptors(
                manifest,
                canonicalDocumentFileNames);

        var actualNames =
            new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

        foreach (string entryPath in Directory.EnumerateFileSystemEntries(
                     directoryPath))
        {
            cancellationToken.ThrowIfCancellationRequested();

            FileAttributes attributes =
                File.GetAttributes(entryPath);

            if ((attributes & FileAttributes.Directory) != 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            string fileName =
                Path.GetFileName(entryPath);

            if (!expected.TryGetValue(
                    fileName,
                    out VaultBackupComponentDescriptor? descriptor))
            {
                return false;
            }

            if (!actualNames.Add(fileName))
            {
                return false;
            }

            if (!await FileMatchesDescriptorAsync(
                    entryPath,
                    descriptor,
                    cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        return actualNames.SetEquals(
            expected.Keys);
    }

    /// <summary>
    /// Requires a document directory to match its validated manifest inventory.
    /// </summary>
    /// <remarks>
    /// Inventory mismatch details are intentionally kept out of exception
    /// messages. Restore callers preserve only the safe operation outcome and
    /// failure classification at their application and logging boundaries.
    /// </remarks>
    /// <param name="directoryPath">
    /// The document directory whose inventory must be verified.
    /// </param>
    /// <param name="manifest">
    /// The validated manifest that defines the required document inventory.
    /// </param>
    /// <param name="canonicalDocumentFileNames">
    /// True when canonical GUID filenames are required; otherwise candidate filenames are expected.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel inventory validation.
    /// </param>
    /// <returns>
    /// A task that completes when the directory matches the manifest inventory.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The directory does not match the validated manifest inventory.
    /// </exception>
    private static async Task EnsureDirectoryMatchesManifestAsync(
        string directoryPath,
        VaultBackupManifest manifest,
        bool canonicalDocumentFileNames,
        CancellationToken cancellationToken)
    {
        bool matchesManifest =
            await DirectoryMatchesManifestAsync(
                directoryPath,
                manifest,
                canonicalDocumentFileNames,
                cancellationToken).ConfigureAwait(false);

        if (!matchesManifest)
        {
            // Avoid a second enumeration that adds filesystem details without changing the validation result.
            throw new InvalidDataException(
                "A document directory does not match its validated manifest inventory.");
        }
    }
    /// <summary>
    /// Creates a validated lookup of the document descriptors by their
    /// expected candidate or canonical filename.
    /// </summary>
    private static Dictionary<string, VaultBackupComponentDescriptor>
        GetExpectedDocumentDescriptors(
            VaultBackupManifest manifest,
            bool canonicalDocumentFileNames)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        if (manifest.Components is null)
        {
            throw new InvalidDataException(
                "A restore manifest has no component inventory.");
        }

        var expected =
            new Dictionary<string, VaultBackupComponentDescriptor>(
                StringComparer.OrdinalIgnoreCase);

        foreach (VaultBackupComponentDescriptor? component
                 in manifest.Components)
        {
            if (component is null ||
                component.Kind != VaultBackupComponentKind.DocumentArtifact)
            {
                continue;
            }

            if (component.DocumentId is not Guid documentId ||
                documentId == Guid.Empty ||
                component.SizeBytes <= 0 ||
                !IsValidSha256(component.Sha256))
            {
                throw new InvalidDataException(
                    "A document artifact descriptor is invalid.");
            }

            string expectedRelativePath =
                VaultBackupComponentPaths.GetDocumentArtifactPath(
                    documentId);

            if (!string.Equals(
                    component.RelativePath,
                    expectedRelativePath,
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "A document artifact descriptor does not use its canonical relative path.");
            }

            string fileName =
                canonicalDocumentFileNames
                    ? $"{documentId:D}.dvault"
                    : $"{documentId:N}.dvault";

            if (!expected.TryAdd(
                    fileName,
                    component))
            {
                throw new InvalidDataException(
                    "A restore manifest contains duplicate document identities.");
            }
        }

        return expected;
    }

    /// <summary>
    /// Finds the single descriptor for one required logical component.
    /// </summary>
    private static VaultBackupComponentDescriptor GetSingleComponentDescriptor(
        VaultBackupManifest manifest,
        VaultBackupComponentKind kind)
    {
        VaultBackupComponentDescriptor[] matches =
            [.. manifest.Components
                .Where(component =>
                    component is not null &&
                    component.Kind == kind)];

        if (matches.Length != 1)
        {
            throw new InvalidDataException(
                $"A restore manifest must contain exactly one '{kind}' component.");
        }

        return matches[0];
    }

    /// <summary>
    /// Verifies a regular file against its exact declared size and SHA-256 digest.
    /// </summary>
    private static async Task VerifyFileMatchesDescriptorAsync(
        string filePath,
        VaultBackupComponentDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        if (!await FileMatchesDescriptorAsync(
                filePath,
                descriptor,
                cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException(
                "A protected candidate component failed its manifest integrity check.");
        }
    }

    /// <summary>
    /// Determines whether a regular file matches the size and SHA-256
    /// digest declared by its component descriptor.
    /// </summary>
    private static async Task<bool> FileMatchesDescriptorAsync(
        string filePath,
        VaultBackupComponentDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        FileAttributes attributes =
            File.GetAttributes(filePath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            return false;
        }

        if (descriptor.SizeBytes <= 0 ||
            !IsValidSha256(descriptor.Sha256))
        {
            return false;
        }

        await using var stream =
            new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        if (stream.Length != descriptor.SizeBytes)
        {
            return false;
        }

        byte[] digest =
            await SHA256.HashDataAsync(
                stream,
                cancellationToken).ConfigureAwait(false);

        try
        {
            string actualDigest =
                Convert.ToHexString(digest);

            if (!string.Equals(
                    actualDigest,
                    descriptor.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            FileAttributes currentAttributes =
                File.GetAttributes(filePath);

            return
                (currentAttributes & FileAttributes.Directory) == 0 &&
                (currentAttributes & FileAttributes.ReparsePoint) == 0 &&
                stream.Length == descriptor.SizeBytes;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digest);
        }
    }

    /// <summary>
    /// Validates that a candidate database or protected key is a regular file.
    /// </summary>
    private static void EnsureRegularFile(
        string filePath)
    {
        FileAttributes attributes =
            File.GetAttributes(filePath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore candidate component is not a supported regular file.");
        }

        var fileInfo =
            new FileInfo(filePath);

        if (!fileInfo.Exists ||
            fileInfo.Length <= 0)
        {
            throw new InvalidDataException(
                "A restore candidate component is missing or empty.");
        }
    }

    /// <summary>
    /// Verifies that a component directory contains exactly the expected
    /// regular files and no unexpected entries.
    /// </summary>
    private static void EnsureDirectoryContainsOnlyRegularFiles(
        string directoryPath,
        IReadOnlyCollection<string> expectedFileNames)
    {
        EnsurePhysicalDirectory(directoryPath);

        var expected =
            new HashSet<string>(
                expectedFileNames,
                StringComparer.OrdinalIgnoreCase);

        var actual =
            new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

        foreach (string entryPath in Directory.EnumerateFileSystemEntries(
                     directoryPath))
        {
            FileAttributes attributes =
                File.GetAttributes(entryPath);

            string fileName =
                Path.GetFileName(entryPath);

            if ((attributes & FileAttributes.Directory) != 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0 ||
                !expected.Contains(fileName) ||
                !actual.Add(fileName))
            {
                throw new InvalidDataException(
                    "A restore candidate component directory contains an unexpected filesystem entry.");
            }
        }

        if (!actual.SetEquals(expected))
        {
            throw new InvalidDataException(
                "A restore candidate component directory is incomplete.");
        }
    }

    /// <summary>
    /// Ensures an operation directory exists as a physical directory.
    /// Existing operation directories are permitted during restart recovery.
    /// </summary>
    private static void EnsureOperationDirectory(
        VaultRestoreOperationPaths paths)
    {
        EnsurePhysicalDirectory(
            paths.RestoreStagingRoot);

        if (!TryGetPathAttributes(
                paths.OperationDirectory,
                out _))
        {
            Directory.CreateDirectory(
                paths.OperationDirectory);
        }

        EnsurePhysicalDirectory(
            paths.OperationDirectory);
    }

    /// <summary>
    /// Rejects SQLite sidecar files that could otherwise be interpreted
    /// alongside a replaced canonical database.
    /// </summary>
    private static void EnsureNoSqliteSidecars(
        string databasePath)
    {
        string[] sidecarPaths =
        [
            $"{databasePath}-wal",
            $"{databasePath}-shm",
            $"{databasePath}-journal"
        ];

        foreach (string sidecarPath in sidecarPaths)
        {
            if (TryGetPathAttributes(
                    sidecarPath,
                    out _))
            {
                throw new InvalidDataException(
                    "A canonical database sidecar exists and prevents safe database promotion.");
            }
        }
    }

    /// <summary>
    /// Checks whether a path exists as a directory. A regular file,
    /// reparse point or path alias is rejected.
    /// </summary>
    private static bool DirectoryEntryExists(
        string directoryPath)
    {
        if (!TryGetPathAttributes(
                directoryPath,
                out FileAttributes attributes))
        {
            return false;
        }

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore directory path is occupied by an unsupported filesystem entry.");
        }

        EnsurePhysicalDirectory(
            directoryPath);

        return true;
    }

    /// <summary>
    /// Reads filesystem attributes without treating a missing path as
    /// an operational failure.
    /// </summary>
    private static bool TryGetPathAttributes(
        string path,
        out FileAttributes attributes)
    {
        try
        {
            attributes =
                File.GetAttributes(path);

            return true;
        }
        catch (FileNotFoundException)
        {
            attributes = default;
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            attributes = default;
            return false;
        }
    }

    /// <summary>
    /// Validates that a directory is an existing regular physical directory
    /// and that resolving it does not redirect the path.
    /// </summary>
    private static void EnsurePhysicalDirectory(
        string directoryPath)
    {
        FileAttributes attributes =
            File.GetAttributes(directoryPath);

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore directory is not a supported physical directory.");
        }

        string expectedPath =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(directoryPath));

        string physicalPath =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                expectedPath);

        if (!string.Equals(
                expectedPath,
                physicalPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A restore directory resolves through an unsupported path alias.");
        }
    }

    /// <summary>
    /// Advances and durably publishes exactly one permitted journal transition.
    /// </summary>
    private async Task<VaultRestoreJournal> AdvanceAsync(
        VaultRestoreJournal currentJournal,
        VaultRestoreJournalPhase nextPhase,
        CancellationToken cancellationToken)
    {
        DateTimeOffset updatedAtUtc =
            DateTimeOffset.UtcNow;

        if (updatedAtUtc < currentJournal.UpdatedAtUtc)
        {
            // Timestamps are diagnostic metadata. Never allow a local
            // clock adjustment to move the journal timestamp backwards.
            updatedAtUtc =
                currentJournal.UpdatedAtUtc;
        }

        VaultRestoreJournal nextJournal =
            currentJournal.TransitionTo(
                nextPhase,
                updatedAtUtc);

        return await _journalStore.PersistTransitionAsync(
            currentJournal,
            nextJournal,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Restricts this coordinator to phases belonging to forward promotion.
    /// </summary>
    private static void ValidateForwardPromotionPhase(
        VaultRestoreJournalPhase phase)
    {
        if (phase is not
            VaultRestoreJournalPhase.Prepared and not
            VaultRestoreJournalPhase.PromotionStarted and not
            VaultRestoreJournalPhase.DatabasePromotionStarted and not
            VaultRestoreJournalPhase.DatabasePromoted and not
            VaultRestoreJournalPhase.DocumentsPromotionStarted and not
            VaultRestoreJournalPhase.PreviousDocumentsPreserved and not
            VaultRestoreJournalPhase.DocumentsPromoted and not
            VaultRestoreJournalPhase.DocumentKeyPromotionStarted and not
            VaultRestoreJournalPhase.DocumentKeyPromoted and not
            VaultRestoreJournalPhase.DatabaseKeyPromotionStarted and not
            VaultRestoreJournalPhase.DatabaseKeyPromoted)
        {
            throw new InvalidOperationException(
                $"Forward component promotion cannot resume from phase '{phase}'.");
        }
    }

    /// <summary>
    /// Validates a SHA-256 digest represented by 64 hexadecimal characters.
    /// </summary>
    private static bool IsValidSha256(
        string? value)
    {
        return value is not null &&
               value.Length == 64 &&
               value.All(Uri.IsHexDigit);
    }
}
