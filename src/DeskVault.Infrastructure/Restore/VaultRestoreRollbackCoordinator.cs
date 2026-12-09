using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Restores and verifies the independently captured previous vault state
/// through durable, restart-safe rollback transitions.
/// </summary>
/// <remarks>
/// The caller must hold exclusive whole-vault maintenance ownership for the
/// complete rollback operation.
///
/// Once rollback has been selected, cancellation is deliberately ignored.
/// The operation must reach either a verified RolledBack state or a durable
/// RecoveryRequired state.
///
/// Candidate directories, the rollback backup and operation-owned document
/// directories are retained. Cleanup is a separate post-terminal policy.
///
/// Staged candidate document artifacts retain their backup GUID N-format
/// filenames. Published canonical document directories and operation-owned
/// copies of those directories use GUID D-format filenames. Directory
/// verification selects the expected convention explicitly.
/// </remarks>
internal sealed class VaultRestoreRollbackCoordinator
{
    private readonly VaultRestoreJournalStore _journalStore;
    private readonly VaultRestoreOperationPathResolver _pathResolver;
    private readonly IVaultRestoreCheckpoint _checkpoint;

    /// <summary>
    /// Initializes the rollback coordinator.
    /// </summary>
    /// <param name="journalStore">
    /// Persists and retrieves the durable restore journal.
    /// </param>
    /// <param name="pathResolver">
    /// Resolves the canonical, candidate and operation-owned filesystem paths.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// A required dependency is null.
    /// </exception>
    public VaultRestoreRollbackCoordinator(
        VaultRestoreJournalStore journalStore,
        VaultRestoreOperationPathResolver pathResolver)
        : this(
            journalStore,
            pathResolver,
            new NoOpVaultRestoreCheckpoint())
    {
    }

    /// <summary>
    /// Initializes the rollback coordinator with its checkpoint observer.
    /// </summary>
    /// <param name="journalStore">Persists durable restore phases.</param>
    /// <param name="pathResolver">Resolves restore operation paths.</param>
    /// <param name="checkpoint">Observes deterministic restore boundaries.</param>
    public VaultRestoreRollbackCoordinator(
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
    /// Restores the previous authoritative vault and durably records
    /// the verified rollback result.
    /// </summary>
    /// <param name="journal">
    /// The expected durable restore operation state.
    /// </param>
    /// <param name="requestedCandidate">
    /// The validated candidate whose promotion was attempted.
    /// </param>
    /// <param name="previousCandidate">
    /// The independently captured and validated previous vault candidate.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel work before rollback is selected.
    /// Cancellation is not observed after the durable rollback decision.
    /// </param>
    /// <returns>
    /// The latest journal state. Successful rollback returns
    /// <see cref="VaultRestoreJournalPhase.RolledBack"/>.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// A candidate, canonical component or operation path does not match
    /// a known and validated restore state.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The persisted journal does not match the supplied operation, or
    /// the operation is already committed.
    /// </exception>
    /// <exception cref="IOException">
    /// A required filesystem operation fails.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation is requested before rollback begins.
    /// </exception>
    internal async Task<VaultRestoreJournal> RollbackAsync(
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

        VaultRestoreJournal? persistedJournal =
            await _journalStore.ReadAsync(
                cancellationToken).ConfigureAwait(false);

        if (persistedJournal != journal)
        {
            throw new InvalidOperationException(
                "The persisted restore journal does not match the expected rollback operation.");
        }

        if (journal.Phase == VaultRestoreJournalPhase.Committed)
        {
            throw new InvalidOperationException(
                "A committed restore operation cannot be rolled back.");
        }

        if (journal.Phase == VaultRestoreJournalPhase.RolledBack)
        {
            return journal;
        }

        VaultRestoreOperationPaths paths =
            _pathResolver.Resolve(journal);

        VaultRestoreJournal currentJournal =
            journal;

        try
        {
            // Validate the non-authoritative recovery sources before selecting
            // or resuming rollback. These sources must remain available.
            await ValidateCandidateAsync(
                requestedCandidate,
                paths.RequestedCandidateDirectory,
                journal.RequestedBackupId,
                journal.VaultIdentity,
                journal.RequestedCandidateDatabaseSha256,
                CancellationToken.None).ConfigureAwait(false);

            await ValidateCandidateAsync(
                previousCandidate,
                paths.PreviousCandidateDirectory,
                journal.PreviousBackupId,
                journal.VaultIdentity,
                journal.PreviousCandidateDatabaseSha256,
                CancellationToken.None).ConfigureAwait(false);

            EnsureOperationDirectory(paths);

            if (!IsRollbackPhase(currentJournal.Phase))
            {
                // Persisting RollbackStarted is the durable decision point.
                // After this transition, interruption must resume rollback,
                // never restart forward promotion.
                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.RollbackStarted,
                        CancellationToken.None).ConfigureAwait(false);
            }

            if (currentJournal.Phase ==
                VaultRestoreJournalPhase.RollbackStarted)
            {
                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.DatabaseRollbackStarted,
                        CancellationToken.None).ConfigureAwait(false);
            }

            if (currentJournal.Phase ==
                VaultRestoreJournalPhase.DatabaseRollbackStarted)
            {
                await RestoreDatabaseAsync(
                    currentJournal,
                    paths,
                    previousCandidate,
                    CancellationToken.None).ConfigureAwait(false);

                await _checkpoint.ReachAsync(
                    new VaultRestoreCheckpoint(
                        VaultRestoreCheckpointKind.DatabaseRollbackCompletedBeforeJournalAdvance),
                    CancellationToken.None).ConfigureAwait(false);

                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.DatabaseRolledBack,
                        CancellationToken.None).ConfigureAwait(false);
            }

            if (currentJournal.Phase ==
                VaultRestoreJournalPhase.DatabaseRolledBack)
            {
                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.DocumentsRollbackStarted,
                        CancellationToken.None).ConfigureAwait(false);
            }

            if (currentJournal.Phase is
                VaultRestoreJournalPhase.DocumentsRollbackStarted or
                VaultRestoreJournalPhase.UncommittedDocumentsPreserved)
            {
                currentJournal =
                    await RestoreDocumentsAsync(
                        currentJournal,
                        paths,
                        requestedCandidate,
                        previousCandidate,
                        CancellationToken.None).ConfigureAwait(false);
            }

            if (currentJournal.Phase ==
                VaultRestoreJournalPhase.DocumentsRolledBack)
            {
                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.DocumentKeyRollbackStarted,
                        CancellationToken.None).ConfigureAwait(false);
            }

            if (currentJournal.Phase ==
                VaultRestoreJournalPhase.DocumentKeyRollbackStarted)
            {
                await RestoreProtectedKeyAsync(
                    Path.Combine(
                        previousCandidate.SecurityDirectory,
                        "master.key"),
                    paths.CanonicalDocumentKeyPath,
                    paths.DocumentKeyTemporaryFilePath,
                    GetSingleComponentDescriptor(
                        previousCandidate.Manifest,
                        VaultBackupComponentKind.DocumentEncryptionKeyRecovery),
                    GetSingleComponentDescriptor(
                        requestedCandidate.Manifest,
                        VaultBackupComponentKind.DocumentEncryptionKeyRecovery),
                    CancellationToken.None).ConfigureAwait(false);

                await _checkpoint.ReachAsync(
                    new VaultRestoreCheckpoint(
                        VaultRestoreCheckpointKind.DocumentEncryptionKeyRestoredBeforeJournalAdvance),
                    CancellationToken.None).ConfigureAwait(false);

                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.DocumentKeyRolledBack,
                        CancellationToken.None).ConfigureAwait(false);
            }

            if (currentJournal.Phase ==
                VaultRestoreJournalPhase.DocumentKeyRolledBack)
            {
                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.DatabaseKeyRollbackStarted,
                        CancellationToken.None).ConfigureAwait(false);
            }

            if (currentJournal.Phase ==
                VaultRestoreJournalPhase.DatabaseKeyRollbackStarted)
            {
                await RestoreProtectedKeyAsync(
                    Path.Combine(
                        previousCandidate.SecurityDirectory,
                        "database.key"),
                    paths.CanonicalDatabaseKeyPath,
                    paths.DatabaseKeyTemporaryFilePath,
                    GetSingleComponentDescriptor(
                        previousCandidate.Manifest,
                        VaultBackupComponentKind.DatabaseEncryptionKeyRecovery),
                    GetSingleComponentDescriptor(
                        requestedCandidate.Manifest,
                        VaultBackupComponentKind.DatabaseEncryptionKeyRecovery),
                    CancellationToken.None).ConfigureAwait(false);

                await _checkpoint.ReachAsync(
                    new VaultRestoreCheckpoint(
                        VaultRestoreCheckpointKind.DatabaseEncryptionKeyRestoredBeforeJournalAdvance),
                    CancellationToken.None).ConfigureAwait(false);

                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.DatabaseKeyRolledBack,
                        CancellationToken.None).ConfigureAwait(false);
            }

            if (currentJournal.Phase ==
                VaultRestoreJournalPhase.DatabaseKeyRolledBack)
            {
                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.RollbackVerificationStarted,
                        CancellationToken.None).ConfigureAwait(false);
            }

            if (currentJournal.Phase ==
                VaultRestoreJournalPhase.RollbackVerificationStarted)
            {
                await VerifyRolledBackVaultAsync(
                    currentJournal,
                    paths,
                    previousCandidate,
                    CancellationToken.None).ConfigureAwait(false);

                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.RollbackVerified,
                        CancellationToken.None).ConfigureAwait(false);
            }

            if (currentJournal.Phase ==
                VaultRestoreJournalPhase.RollbackVerified)
            {
                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.RolledBack,
                        CancellationToken.None).ConfigureAwait(false);
            }

            if (currentJournal.Phase !=
                VaultRestoreJournalPhase.RolledBack)
            {
                throw new InvalidOperationException(
                    $"Rollback stopped at unsupported phase '{currentJournal.Phase}'.");
            }

            return currentJournal;
        }
        catch
        {
            // A filesystem operation or journal transition may have completed
            // immediately before an exception was observed. Read the durable
            // journal before deciding whether RecoveryRequired is still needed.
            await TryMarkRecoveryRequiredAsync(
                journal.OperationId).ConfigureAwait(false);

            throw;
        }
    }

    /// <summary>
    /// Restores the previous migrated database to the canonical database path.
    /// </summary>
    /// <param name="journal">
    /// The immutable operation identity and expected database fingerprints.
    /// </param>
    /// <param name="paths">
    /// The deterministic paths associated with the operation.
    /// </param>
    /// <param name="previousCandidate">
    /// The validated previous-state candidate database source.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used for filesystem fingerprinting and promotion.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The canonical database does not match a known state or the restored
    /// database does not match the previous candidate fingerprint.
    /// </exception>
    /// <exception cref="IOException">
    /// A required database filesystem operation fails.
    /// </exception>
    private static async Task RestoreDatabaseAsync(
        VaultRestoreJournal journal,
        VaultRestoreOperationPaths paths,
        VaultRestoreCandidate previousCandidate,
        CancellationToken cancellationToken)
    {
        EnsureNoSqliteSidecars(
            paths.CanonicalDatabasePath);

        string currentFingerprint =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                paths.CanonicalDatabasePath,
                cancellationToken).ConfigureAwait(false);

        // Only the pre-restore canonical database, requested candidate database
        // or previous candidate database is an accepted rollback starting state.
        bool isKnownState =
            FingerprintsEqual(
                currentFingerprint,
                journal.CanonicalDatabaseSha256) ||
            FingerprintsEqual(
                currentFingerprint,
                journal.RequestedCandidateDatabaseSha256) ||
            FingerprintsEqual(
                currentFingerprint,
                journal.PreviousCandidateDatabaseSha256);

        if (!isKnownState)
        {
            throw new InvalidDataException(
                "The canonical database does not match a known restore or rollback state.");
        }

        // Reapplying the same candidate is safe after interruption because the
        // candidate remains unchanged and the publication uses a deterministic
        // operation-owned temporary path.
        if (!FingerprintsEqual(
                currentFingerprint,
                journal.PreviousCandidateDatabaseSha256))
        {
            await VaultRestoreFilePromoter.PromoteFileAsync(
                previousCandidate.DatabasePath,
                paths.CanonicalDatabasePath,
                paths.DatabaseTemporaryFilePath,
                cancellationToken).ConfigureAwait(false);
        }

        string restoredFingerprint =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                paths.CanonicalDatabasePath,
                cancellationToken).ConfigureAwait(false);

        if (!FingerprintsEqual(
                restoredFingerprint,
                journal.PreviousCandidateDatabaseSha256))
        {
            throw new InvalidDataException(
                "The restored canonical database does not match the previous candidate.");
        }
    }

    /// <summary>
    /// Restores the previous document directory and preserves any promoted
    /// requested document directory under the operation workspace.
    /// </summary>
    /// <param name="currentJournal">
    /// The durable document rollback phase.
    /// </param>
    /// <param name="paths">
    /// The deterministic canonical and operation-owned document paths.
    /// </param>
    /// <param name="requestedCandidate">
    /// The requested candidate whose document inventory may need preservation.
    /// </param>
    /// <param name="previousCandidate">
    /// The previous candidate whose document inventory must become canonical.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used for manifest verification.
    /// </param>
    /// <returns>
    /// The latest durable document rollback phase.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The current document directories do not match a known promotion or
    /// rollback boundary.
    /// </exception>
    /// <exception cref="IOException">
    /// A required directory transition fails.
    /// </exception>
    private async Task<VaultRestoreJournal> RestoreDocumentsAsync(
        VaultRestoreJournal currentJournal,
        VaultRestoreOperationPaths paths,
        VaultRestoreCandidate requestedCandidate,
        VaultRestoreCandidate previousCandidate,
        CancellationToken cancellationToken)
    {
        bool canonicalExists =
            DirectoryEntryExists(
                paths.CanonicalDocumentsDirectory);

        bool previousExists =
            DirectoryEntryExists(
                paths.PreviousDocumentsDirectory);

        bool uncommittedExists =
            DirectoryEntryExists(
                paths.UncommittedDocumentsDirectory);

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.DocumentsRollbackStarted)
        {
            if (uncommittedExists)
            {
                // The uncommitted directory is preserved from a promoted
                // canonical directory, so its filenames use GUID D format.
                await EnsureDirectoryMatchesManifestAsync(
                    paths.UncommittedDocumentsDirectory,
                    requestedCandidate.Manifest,
                    canonicalDocumentFileNames: true,
                    cancellationToken).ConfigureAwait(false);

                if (canonicalExists)
                {
                    if (previousExists ||
                        !await DirectoryMatchesManifestAsync(
                            paths.CanonicalDocumentsDirectory,
                            previousCandidate.Manifest,
                            canonicalDocumentFileNames: true,
                            cancellationToken).ConfigureAwait(false))
                    {
                        throw new InvalidDataException(
                            "The document directories do not match a known interrupted rollback boundary.");
                    }

                    // The previous directory was already restored before the
                    // process terminated. Only its journal update remains.
                    return await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.DocumentsRolledBack,
                        cancellationToken).ConfigureAwait(false);
                }

                if (!previousExists)
                {
                    throw new InvalidDataException(
                        "The previous document directory is missing during rollback recovery.");
                }

                await EnsureDirectoryMatchesManifestAsync(
                    paths.PreviousDocumentsDirectory,
                    previousCandidate.Manifest,
                    canonicalDocumentFileNames: true,
                    cancellationToken).ConfigureAwait(false);

                currentJournal =
                    await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.UncommittedDocumentsPreserved,
                        cancellationToken).ConfigureAwait(false);
            }
            else if (previousExists)
            {
                await EnsureDirectoryMatchesManifestAsync(
                    paths.PreviousDocumentsDirectory,
                    previousCandidate.Manifest,
                    canonicalDocumentFileNames: true,
                    cancellationToken).ConfigureAwait(false);

                if (canonicalExists)
                {
                    await EnsureDirectoryMatchesManifestAsync(
                        paths.CanonicalDocumentsDirectory,
                        requestedCandidate.Manifest,
                        canonicalDocumentFileNames: true,
                        cancellationToken).ConfigureAwait(false);

                    // Preserve the requested document state before restoring
                    // the previous state to the canonical location.
                    VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                        paths.CanonicalDocumentsDirectory,
                        paths.UncommittedDocumentsDirectory);

                    await _checkpoint.ReachAsync(
                        new VaultRestoreCheckpoint(
                            VaultRestoreCheckpointKind.UncommittedDocumentsPreservedBeforeJournalAdvance),
                        CancellationToken.None).ConfigureAwait(false);

                    await EnsureDirectoryMatchesManifestAsync(
                        paths.UncommittedDocumentsDirectory,
                        requestedCandidate.Manifest,
                        canonicalDocumentFileNames: true,
                        cancellationToken).ConfigureAwait(false);

                    currentJournal =
                        await AdvanceAsync(
                            currentJournal,
                            VaultRestoreJournalPhase.UncommittedDocumentsPreserved,
                            cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // The previous directory was preserved during forward
                    // promotion, but the requested directory was not installed.
                    VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                        paths.PreviousDocumentsDirectory,
                        paths.CanonicalDocumentsDirectory);
                    await _checkpoint.ReachAsync(
                        new VaultRestoreCheckpoint(
                            VaultRestoreCheckpointKind.PreviousDocumentsRestoredBeforeJournalAdvance),
                        CancellationToken.None).ConfigureAwait(false);

                    await EnsureDirectoryMatchesManifestAsync(
                        paths.CanonicalDocumentsDirectory,
                        previousCandidate.Manifest,
                        canonicalDocumentFileNames: true,
                        cancellationToken).ConfigureAwait(false);

                    return await AdvanceAsync(
                        currentJournal,
                        VaultRestoreJournalPhase.DocumentsRolledBack,
                        cancellationToken).ConfigureAwait(false);
                }
            }
            else if (canonicalExists &&
                     await DirectoryMatchesManifestAsync(
                         paths.CanonicalDocumentsDirectory,
                         previousCandidate.Manifest,
                         canonicalDocumentFileNames: true,
                         cancellationToken).ConfigureAwait(false))
            {
                // Forward document promotion had not moved the original
                // directory. The canonical inventory already represents
                // the previous candidate.
                return await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.DocumentsRolledBack,
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                throw new InvalidDataException(
                    "The previous document directory cannot be established from the recorded rollback state.");
            }
        }

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.UncommittedDocumentsPreserved)
        {
            await EnsureDirectoryMatchesManifestAsync(
                paths.UncommittedDocumentsDirectory,
                requestedCandidate.Manifest,
                canonicalDocumentFileNames: true,
                cancellationToken).ConfigureAwait(false);

            canonicalExists =
                DirectoryEntryExists(
                    paths.CanonicalDocumentsDirectory);

            previousExists =
                DirectoryEntryExists(
                    paths.PreviousDocumentsDirectory);

            if (canonicalExists)
            {
                if (previousExists ||
                    !await DirectoryMatchesManifestAsync(
                        paths.CanonicalDocumentsDirectory,
                        previousCandidate.Manifest,
                        canonicalDocumentFileNames: true,
                        cancellationToken).ConfigureAwait(false))
                {
                    throw new InvalidDataException(
                        "The canonical document directory does not match the completed rollback transition.");
                }

                // The previous directory move completed immediately before
                // termination, so the canonical inventory proves completion.
                return await AdvanceAsync(
                    currentJournal,
                    VaultRestoreJournalPhase.DocumentsRolledBack,
                    cancellationToken).ConfigureAwait(false);
            }

            if (!previousExists)
            {
                throw new InvalidDataException(
                    "The preserved previous document directory is unavailable.");
            }

            await EnsureDirectoryMatchesManifestAsync(
                paths.PreviousDocumentsDirectory,
                previousCandidate.Manifest,
                canonicalDocumentFileNames: true,
                cancellationToken).ConfigureAwait(false);

            VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                paths.PreviousDocumentsDirectory,
                paths.CanonicalDocumentsDirectory);
            await _checkpoint.ReachAsync(
                new VaultRestoreCheckpoint(
                    VaultRestoreCheckpointKind.PreviousDocumentsRestoredBeforeJournalAdvance),
                CancellationToken.None).ConfigureAwait(false);

            await EnsureDirectoryMatchesManifestAsync(
                paths.CanonicalDocumentsDirectory,
                previousCandidate.Manifest,
                canonicalDocumentFileNames: true,
                cancellationToken).ConfigureAwait(false);

            return await AdvanceAsync(
                currentJournal,
                VaultRestoreJournalPhase.DocumentsRolledBack,
                cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            "The document rollback helper received an unsupported journal phase.");
    }

    /// <summary>
    /// Restores one protected key artifact from the previous candidate.
    /// </summary>
    /// <param name="previousCandidateKeyPath">
    /// The protected key artifact from the previous candidate.
    /// </param>
    /// <param name="canonicalKeyPath">
    /// The canonical protected key destination.
    /// </param>
    /// <param name="temporaryKeyPath">
    /// The deterministic operation-owned temporary file path.
    /// </param>
    /// <param name="previousDescriptor">
    /// The expected previous protected-key descriptor.
    /// </param>
    /// <param name="requestedDescriptor">
    /// The requested protected-key descriptor used to identify the other
    /// known canonical state.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used for descriptor verification and file promotion.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The canonical key is not one of the two known states or the restored
    /// key does not match the previous descriptor.
    /// </exception>
    /// <exception cref="IOException">
    /// A required protected-key filesystem operation fails.
    /// </exception>
    private static async Task RestoreProtectedKeyAsync(
        string previousCandidateKeyPath,
        string canonicalKeyPath,
        string temporaryKeyPath,
        VaultBackupComponentDescriptor previousDescriptor,
        VaultBackupComponentDescriptor requestedDescriptor,
        CancellationToken cancellationToken)
    {
        bool canonicalMatchesPrevious =
            await FileMatchesDescriptorAsync(
                canonicalKeyPath,
                previousDescriptor,
                cancellationToken).ConfigureAwait(false);

        bool canonicalMatchesRequested =
            await FileMatchesDescriptorAsync(
                canonicalKeyPath,
                requestedDescriptor,
                cancellationToken).ConfigureAwait(false);

        if (!canonicalMatchesPrevious &&
            !canonicalMatchesRequested)
        {
            throw new InvalidDataException(
                "A canonical protected key does not match either known restore state.");
        }

        if (!canonicalMatchesPrevious)
        {
            await VaultRestoreFilePromoter.PromoteFileAsync(
                previousCandidateKeyPath,
                canonicalKeyPath,
                temporaryKeyPath,
                cancellationToken).ConfigureAwait(false);
        }

        if (!await FileMatchesDescriptorAsync(
                canonicalKeyPath,
                previousDescriptor,
                cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException(
                "A restored protected key does not match the previous candidate.");
        }
    }

    /// <summary>
    /// Verifies the complete previous vault at its canonical filesystem paths.
    /// </summary>
    /// <param name="journal">
    /// The immutable operation identity and expected database fingerprint.
    /// </param>
    /// <param name="paths">
    /// The canonical paths to verify.
    /// </param>
    /// <param name="previousCandidate">
    /// The validated previous-state manifest used for document and key checks.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used for database, document and key verification.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// Any canonical component does not match the previous candidate.
    /// </exception>
    private static async Task VerifyRolledBackVaultAsync(
        VaultRestoreJournal journal,
        VaultRestoreOperationPaths paths,
        VaultRestoreCandidate previousCandidate,
        CancellationToken cancellationToken)
    {
        string databaseFingerprint =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                paths.CanonicalDatabasePath,
                cancellationToken).ConfigureAwait(false);

        if (!FingerprintsEqual(
                databaseFingerprint,
                journal.PreviousCandidateDatabaseSha256))
        {
            throw new InvalidDataException(
                "The rolled-back database failed final fingerprint verification.");
        }

        await EnsureDirectoryMatchesManifestAsync(
            paths.CanonicalDocumentsDirectory,
            previousCandidate.Manifest,
            canonicalDocumentFileNames: true,
            cancellationToken).ConfigureAwait(false);

        await VerifyCanonicalKeyAsync(
            paths.CanonicalDocumentKeyPath,
            previousCandidate.Manifest,
            VaultBackupComponentKind.DocumentEncryptionKeyRecovery,
            cancellationToken).ConfigureAwait(false);

        await VerifyCanonicalKeyAsync(
            paths.CanonicalDatabaseKeyPath,
            previousCandidate.Manifest,
            VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Validates a candidate's journal identity, physical directory layout,
    /// migrated database fingerprint, protected keys and document inventory.
    /// </summary>
    /// <param name="candidate">
    /// The candidate to validate.
    /// </param>
    /// <param name="expectedCandidateDirectory">
    /// The deterministic directory derived from the journal.
    /// </param>
    /// <param name="expectedBackupId">
    /// The backup identity expected by the journal.
    /// </param>
    /// <param name="expectedVaultIdentity">
    /// The logical vault identity expected by the journal.
    /// </param>
    /// <param name="expectedDatabaseSha256">
    /// The expected fingerprint of the migrated candidate database.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used for candidate file verification.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The candidate does not match its journal identity or its component
    /// inventory fails validation.
    /// </exception>
    private static async Task ValidateCandidateAsync(
        VaultRestoreCandidate candidate,
        string expectedCandidateDirectory,
        Guid expectedBackupId,
        string expectedVaultIdentity,
        string expectedDatabaseSha256,
        CancellationToken cancellationToken)
    {
        if (candidate.Manifest.BackupId != expectedBackupId ||
            !string.Equals(
                candidate.Manifest.VaultIdentity,
                expectedVaultIdentity,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A rollback candidate does not match the backup and vault identities in the journal.");
        }

        string actualDirectory =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(candidate.CandidateDirectory));

        string expectedDirectory =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(expectedCandidateDirectory));

        if (!string.Equals(
                actualDirectory,
                expectedDirectory,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A rollback candidate does not reside in its journal-derived directory.");
        }

        EnsurePhysicalDirectory(candidate.CandidateDirectory);
        EnsurePhysicalDirectory(
            Path.Combine(candidate.CandidateDirectory, "Database"));
        EnsurePhysicalDirectory(candidate.DocumentsDirectory);
        EnsurePhysicalDirectory(candidate.SecurityDirectory);

        EnsureDirectoryContainsOnlyRegularFiles(
            Path.Combine(candidate.CandidateDirectory, "Database"),
            ["DeskVault.db"]);

        EnsureDirectoryContainsOnlyRegularFiles(
            candidate.SecurityDirectory,
            ["master.key", "database.key"]);

        string actualDatabaseSha256 =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                candidate.DatabasePath,
                cancellationToken).ConfigureAwait(false);

        if (!VaultRestoreDatabaseFingerprint.IsValidSha256(
                candidate.DatabaseSha256) ||
            !FingerprintsEqual(
                candidate.DatabaseSha256,
                expectedDatabaseSha256) ||
            !FingerprintsEqual(
                actualDatabaseSha256,
                expectedDatabaseSha256))
        {
            throw new InvalidDataException(
                "A rollback candidate database does not match its journal fingerprint.");
        }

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
                "A rollback candidate database descriptor is invalid.");
        }

        VaultBackupComponentDescriptor documentKeyDescriptor =
            GetSingleComponentDescriptor(
                candidate.Manifest,
                VaultBackupComponentKind.DocumentEncryptionKeyRecovery);

        VaultBackupComponentDescriptor databaseKeyDescriptor =
            GetSingleComponentDescriptor(
                candidate.Manifest,
                VaultBackupComponentKind.DatabaseEncryptionKeyRecovery);

        if (!string.Equals(
                documentKeyDescriptor.RelativePath,
                VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,
                StringComparison.Ordinal) ||
            !string.Equals(
                databaseKeyDescriptor.RelativePath,
                VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "A rollback candidate protected-key descriptor path is invalid.");
        }

        await VerifyFileMatchesDescriptorAsync(
            Path.Combine(candidate.SecurityDirectory, "master.key"),
            documentKeyDescriptor,
            cancellationToken).ConfigureAwait(false);

        await VerifyFileMatchesDescriptorAsync(
            Path.Combine(candidate.SecurityDirectory, "database.key"),
            databaseKeyDescriptor,
            cancellationToken).ConfigureAwait(false);

        // A staged candidate is copied from a backup set and retains the
        // backup's GUID N-format document filenames.
        await EnsureDirectoryMatchesManifestAsync(
            candidate.DocumentsDirectory,
            candidate.Manifest,
            canonicalDocumentFileNames: false,
            cancellationToken).ConfigureAwait(false);

        // One database snapshot, two protected key components and the
        // declared document artifacts form the complete supported manifest.
        if (candidate.Manifest.Components.Count !=
            3 + GetExpectedDocumentDescriptors(
                candidate.Manifest,
                canonicalDocumentFileNames: false).Count)
        {
            throw new InvalidDataException(
                "A rollback candidate contains unsupported manifest components.");
        }
    }

    /// <summary>
    /// Verifies one canonical protected key against its previous-candidate
    /// manifest descriptor.
    /// </summary>
    /// <param name="filePath">
    /// The canonical protected key path.
    /// </param>
    /// <param name="manifest">
    /// The previous candidate manifest.
    /// </param>
    /// <param name="kind">
    /// The required protected-key component kind.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to calculate the component digest.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The canonical key does not match its previous-candidate descriptor.
    /// </exception>
    private static async Task VerifyCanonicalKeyAsync(
        string filePath,
        VaultBackupManifest manifest,
        VaultBackupComponentKind kind,
        CancellationToken cancellationToken)
    {
        VaultBackupComponentDescriptor descriptor =
            GetSingleComponentDescriptor(
                manifest,
                kind);

        if (!await FileMatchesDescriptorAsync(
                filePath,
                descriptor,
                cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException(
                "A canonical protected key failed rollback verification.");
        }
    }

    /// <summary>
    /// Requires a document directory to match the exact inventory and
    /// integrity descriptors in the supplied manifest.
    /// </summary>
    /// <param name="directoryPath">
    /// The document directory to verify.
    /// </param>
    /// <param name="manifest">
    /// The manifest describing the expected document artifacts.
    /// </param>
    /// <param name="canonicalDocumentFileNames">
    /// True when the directory uses canonical GUID D-format filenames;
    /// otherwise false for candidate GUID N-format filenames.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used for file inventory and digest verification.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The directory does not match the expected manifest inventory.
    /// </exception>
    private static async Task EnsureDirectoryMatchesManifestAsync(
        string directoryPath,
        VaultBackupManifest manifest,
        bool canonicalDocumentFileNames,
        CancellationToken cancellationToken)
    {
        if (!await DirectoryMatchesManifestAsync(
                directoryPath,
                manifest,
                canonicalDocumentFileNames,
                cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException(
                "A document directory does not match the expected manifest inventory.");
        }
    }

    /// <summary>
    /// Determines whether a document directory contains exactly the files
    /// declared by the manifest, with matching sizes and SHA-256 digests.
    /// </summary>
    /// <param name="directoryPath">
    /// The directory to inspect.
    /// </param>
    /// <param name="manifest">
    /// The manifest defining the expected document inventory.
    /// </param>
    /// <param name="canonicalDocumentFileNames">
    /// True when the directory contains canonical GUID D-format filenames;
    /// false when it contains staged candidate GUID N-format filenames.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used during inventory and file verification.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when every declared document artifact is
    /// present and valid and no unexpected entry exists; otherwise false.
    /// </returns>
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

        FileAttributes directoryAttributes =
            File.GetAttributes(directoryPath);

        if ((directoryAttributes & FileAttributes.Directory) == 0 ||
            (directoryAttributes & FileAttributes.ReparsePoint) != 0)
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
                    out VaultBackupComponentDescriptor? descriptor) ||
                !actualNames.Add(fileName))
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

        return actualNames.SetEquals(expected.Keys);
    }

    /// <summary>
    /// Builds a filename-to-descriptor lookup for the document artifacts
    /// declared by a manifest, using the filename convention of the directory
    /// being verified.
    /// </summary>
    /// <param name="manifest">
    /// The manifest whose document descriptors are inspected.
    /// </param>
    /// <param name="canonicalDocumentFileNames">
    /// True to use GUID D-format names for published canonical directories;
    /// false to use GUID N-format names for staged backup candidates.
    /// </param>
    /// <returns>
    /// A case-insensitive lookup keyed by the expected encrypted-artifact filename.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// A document descriptor is incomplete, duplicated or uses a noncanonical path.
    /// </exception>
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
                !VaultRestoreDatabaseFingerprint.IsValidSha256(
                    component.Sha256))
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
    /// Finds and returns the single descriptor for a required logical component.
    /// </summary>
    /// <param name="manifest">
    /// The manifest to inspect.
    /// </param>
    /// <param name="kind">
    /// The required component kind.
    /// </param>
    /// <returns>
    /// The unique matching descriptor.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The manifest does not contain exactly one matching descriptor.
    /// </exception>
    private static VaultBackupComponentDescriptor GetSingleComponentDescriptor(
        VaultBackupManifest manifest,
        VaultBackupComponentKind kind)
    {
        VaultBackupComponentDescriptor[] matches =
            [.. manifest.Components.Where(
                component =>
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
    /// Requires a regular component file to match its declared size and digest.
    /// </summary>
    /// <param name="filePath">
    /// The file to verify.
    /// </param>
    /// <param name="descriptor">
    /// The expected component descriptor.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used during file hashing.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The component does not match its descriptor.
    /// </exception>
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
                "A candidate component failed its manifest integrity check.");
        }
    }

    /// <summary>
    /// Determines whether a regular file matches the exact size and SHA-256
    /// digest declared by its component descriptor.
    /// </summary>
    /// <param name="filePath">
    /// The file to inspect.
    /// </param>
    /// <param name="descriptor">
    /// The expected size and digest.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used during hashing.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the file matches the descriptor;
    /// otherwise false.
    /// </returns>
    private static async Task<bool> FileMatchesDescriptorAsync(
        string filePath,
        VaultBackupComponentDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        FileAttributes attributes;

        try
        {
            attributes =
                File.GetAttributes(filePath);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0 ||
            descriptor.SizeBytes <= 0 ||
            !VaultRestoreDatabaseFingerprint.IsValidSha256(
                descriptor.Sha256))
        {
            return false;
        }

        string? parentDirectory =
            Path.GetDirectoryName(filePath);

        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            return false;
        }

        EnsurePhysicalDirectory(parentDirectory);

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

            if (!FingerprintsEqual(
                    actualDigest,
                    descriptor.Sha256))
            {
                return false;
            }

            // Recheck the entry after hashing to detect a type or length
            // change while its contents were being verified.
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
    /// Requires a component directory to contain exactly the expected regular
    /// files and no additional entries.
    /// </summary>
    /// <param name="directoryPath">
    /// The component directory to inspect.
    /// </param>
    /// <param name="expectedFileNames">
    /// The required file names.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The directory is redirected, contains an unexpected entry or is missing
    /// a required file.
    /// </exception>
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
                    "A restore component directory contains an unexpected filesystem entry.");
            }
        }

        if (!actual.SetEquals(expected))
        {
            throw new InvalidDataException(
                "A restore component directory is missing a required file.");
        }
    }

    /// <summary>
    /// Requires a path to resolve to an existing physical directory without
    /// a final reparse point or a redirected physical path.
    /// </summary>
    /// <param name="directoryPath">
    /// The directory to verify.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The path is not a supported physical directory.
    /// </exception>
    private static void EnsurePhysicalDirectory(
        string directoryPath)
    {
        FileAttributes attributes =
            File.GetAttributes(directoryPath);

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore operation path is not a supported physical directory.");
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
                "A restore operation path resolves through an unsupported filesystem alias.");
        }
    }

    /// <summary>
    /// Determines whether any filesystem entry occupies the supplied path.
    /// </summary>
    /// <param name="path">
    /// The path to inspect.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when an entry exists; otherwise false.
    /// </returns>
    private static bool DirectoryEntryExists(
        string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Rejects database rollback while SQLite auxiliary files remain beside
    /// the canonical database.
    /// </summary>
    /// <param name="databasePath">
    /// The canonical database path.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// A WAL, SHM or rollback-journal sidecar exists.
    /// </exception>
    private static void EnsureNoSqliteSidecars(
        string databasePath)
    {
        string[] sidecars =
        [
            $"{databasePath}-wal",
            $"{databasePath}-shm",
            $"{databasePath}-journal"
        ];

        if (sidecars.Any(DirectoryEntryExists))
        {
            throw new InvalidDataException(
                "SQLite auxiliary files prevent safe database rollback.");
        }
    }

    /// <summary>
    /// Compares two hexadecimal fingerprints without case sensitivity.
    /// </summary>
    /// <param name="first">
    /// The first fingerprint.
    /// </param>
    /// <param name="second">
    /// The second fingerprint.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when both fingerprints are equal;
    /// otherwise false.
    /// </returns>
    private static bool FingerprintsEqual(
        string first,
        string second)
    {
        return string.Equals(
            first,
            second,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines whether a journal phase represents an already selected
    /// rollback operation.
    /// </summary>
    /// <param name="phase">
    /// The journal phase to inspect.
    /// </param>
    /// <returns>
    /// <see langword="true"/> for a rollback phase; otherwise false.
    /// </returns>
    private static bool IsRollbackPhase(
        VaultRestoreJournalPhase phase)
    {
        return phase is
            VaultRestoreJournalPhase.RollbackStarted or
            VaultRestoreJournalPhase.DatabaseRollbackStarted or
            VaultRestoreJournalPhase.DatabaseRolledBack or
            VaultRestoreJournalPhase.DocumentsRollbackStarted or
            VaultRestoreJournalPhase.UncommittedDocumentsPreserved or
            VaultRestoreJournalPhase.DocumentsRolledBack or
            VaultRestoreJournalPhase.DocumentKeyRollbackStarted or
            VaultRestoreJournalPhase.DocumentKeyRolledBack or
            VaultRestoreJournalPhase.DatabaseKeyRollbackStarted or
            VaultRestoreJournalPhase.DatabaseKeyRolledBack or
            VaultRestoreJournalPhase.RollbackVerificationStarted or
            VaultRestoreJournalPhase.RollbackVerified;
    }

    /// <summary>
    /// Ensures the operation workspace exists as a physical directory.
    /// </summary>
    /// <param name="paths">
    /// The deterministic paths associated with the active restore operation.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The restore staging or operation directory is not a supported physical
    /// directory.
    /// </exception>
    private static void EnsureOperationDirectory(
        VaultRestoreOperationPaths paths)
    {
        EnsurePhysicalDirectory(
            paths.RestoreStagingRoot);

        if (!DirectoryEntryExists(
                paths.OperationDirectory))
        {
            Directory.CreateDirectory(
                paths.OperationDirectory);
        }

        EnsurePhysicalDirectory(
            paths.OperationDirectory);
    }

    /// <summary>
    /// Creates and durably persists one permitted journal transition.
    /// </summary>
    /// <param name="currentJournal">
    /// The currently persisted journal snapshot.
    /// </param>
    /// <param name="nextPhase">
    /// The next permitted journal phase.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used during journal persistence.
    /// </param>
    /// <returns>
    /// The persisted journal snapshot.
    /// </returns>
    private async Task<VaultRestoreJournal> AdvanceAsync(
        VaultRestoreJournal currentJournal,
        VaultRestoreJournalPhase nextPhase,
        CancellationToken cancellationToken)
    {
        DateTimeOffset updatedAtUtc =
            DateTimeOffset.UtcNow;

        if (updatedAtUtc < currentJournal.UpdatedAtUtc)
        {
            // Journal timestamps are diagnostic only. Keep them monotonic
            // when the local system clock moves backwards.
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
    /// Attempts to persist RecoveryRequired for a nonterminal operation
    /// after rollback fails.
    /// </summary>
    /// <param name="operationId">
    /// The restore operation identity that must remain blocked.
    /// </param>
    /// <remarks>
    /// This is best-effort because journal storage itself may be the source
    /// of the failure. A remaining nonterminal journal is also a startup
    /// recovery boundary.
    /// </remarks>
    private async Task TryMarkRecoveryRequiredAsync(
        Guid operationId)
    {
        try
        {
            VaultRestoreJournal? persisted =
                await _journalStore.ReadAsync(
                    CancellationToken.None).ConfigureAwait(false);

            if (persisted is null ||
                persisted.OperationId != operationId ||
                persisted.Phase is
                    VaultRestoreJournalPhase.Committed or
                    VaultRestoreJournalPhase.RolledBack or
                    VaultRestoreJournalPhase.RecoveryRequired)
            {
                return;
            }

            await AdvanceAsync(
                persisted,
                VaultRestoreJournalPhase.RecoveryRequired,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Preserve the original rollback failure. Do not hide it with
            // a secondary failure while trying to persist recovery status.
        }
    }
}
