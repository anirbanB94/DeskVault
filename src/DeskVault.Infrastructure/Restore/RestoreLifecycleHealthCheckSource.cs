using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using System.Security;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Assesses durable restore-journal, preparation-intent and residual
/// restore-artifact evidence after normal active-use admission.
/// </summary>
/// <remarks>
/// The host must invoke this source only after it has successfully obtained
/// and retained the normal shared active-use admission lease.
///
/// The source reads only through the existing restore journal store and
/// operation path resolver. Those components remain authoritative for
/// journal validation, preparation-intent validation and the no-orphan rule.
///
/// The source never acquires or releases active-use admission, never requests
/// exclusive maintenance ownership, and never performs restore recovery,
/// cleanup, adoption or filesystem mutation.
///
/// The source publishes only controlled health metadata. It does not expose
/// operation identifiers, paths, journal contents, exception details,
/// credentials, protected key material or document content.
/// </remarks>
public sealed class RestoreLifecycleHealthCheckSource
    : IVaultHealthCheckSource
{
    /// <summary>
    /// The stable identity of this health evidence source.
    /// </summary>
    private const VaultHealthSourceId RestoreSourceId =
        VaultHealthSourceId.RestoreLifecycle;

    /// <summary>
    /// Reads and validates the durable restore journal and preparation intent.
    /// </summary>
    private readonly VaultRestoreJournalStore _journalStore;

    /// <summary>
    /// Reuses the authoritative restore path and no-orphan validation rules.
    /// </summary>
    private readonly VaultRestoreOperationPathResolver _pathResolver;

    /// <summary>
    /// Initializes the restore lifecycle health evidence source.
    /// </summary>
    /// <param name="journalStore">
    /// The authoritative durable restore journal and preparation-intent store.
    /// </param>
    /// <param name="pathResolver">
    /// The existing resolver for restore operation paths and unowned artifacts.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when either dependency is null.
    /// </exception>
    public RestoreLifecycleHealthCheckSource(
        VaultRestoreJournalStore journalStore,
        VaultRestoreOperationPathResolver pathResolver)
    {
        ArgumentNullException.ThrowIfNull(journalStore);
        ArgumentNullException.ThrowIfNull(pathResolver);

        _journalStore = journalStore;
        _pathResolver = pathResolver;
    }

    /// <inheritdoc />
    public VaultHealthSourceId SourceId => RestoreSourceId;

    /// <inheritdoc />
    public async Task<VaultHealthSourceResult> AssessAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        VaultRestoreJournal? journal;

        try
        {
            journal =
                await _journalStore.ReadAsync(
                    cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            // A journal directory with no valid authoritative journal must
            // still be judged by the existing no-orphan rule. Do not parse
            // the journal independently or infer authority from its filename.
            return ClassifyInvalidMetadataUsingNoOrphanRule(
                cancellationToken);
        }
        catch (Exception exception) when (
            IsEvidenceUnavailable(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Journal access may fail while the independently stored
            // preparation intent remains readable. Preserve that verified
            // contradiction without claiming that the full evidence set
            // was successfully inspected.
            return await ClassifyUnavailableJournalAsync(
                cancellationToken).ConfigureAwait(false);
        }

        bool unexpectedStateObserved = false;

        try
        {
            if (journal is not null)
            {
                // The store has already validated the durable journal.
                // Reuse the path resolver's validation and canonical-boundary
                // checks without selecting or changing any authority.
                _ = _pathResolver.Resolve(journal);

                // Startup admission should have resolved every journal phase,
                // including terminal cleanup, before returning its shared lease.
                unexpectedStateObserved = true;
            }

            // Read the intent even when a journal exists. A retained intent
            // after admission is itself contradictory; its relationship to
            // a journal must not be used to make an independent authority choice.
            VaultRestorePreparationIntent? preparationIntent =
                await _journalStore.ReadPreparationIntentAsync(
                    cancellationToken).ConfigureAwait(false);

            if (preparationIntent is not null)
            {
                // Reuse the same deterministic path derivation and validation
                // as startup recovery. Derived paths are never returned.
                _ = _pathResolver.Resolve(preparationIntent);

                unexpectedStateObserved = true;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            IsEvidenceUnavailable(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Preserve any independently verified contradictory state while
            // recording that the remaining restore evidence is incomplete.
            return unexpectedStateObserved
                ? CreateIncompleteResultWithUnexpectedState()
                : CreateEvidenceUnavailableResult();
        }

        if (unexpectedStateObserved)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return CreateUnexpectedStateResult();
        }

        try
        {
            // With no authoritative journal or intent, the existing resolver
            // decides whether any unowned restore artifacts remain.
            _pathResolver.EnsureNoOrphanedRestoreArtifacts();
        }
        catch (InvalidDataException)
        {
            // The resolver has established that retained artifacts exist
            // without an authoritative journal or preparation intent.
            cancellationToken.ThrowIfCancellationRequested();
            return CreateUnexpectedStateResult();
        }
        catch (Exception exception) when (
            IsEvidenceUnavailable(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return CreateEvidenceUnavailableResult();
        }

        cancellationToken.ThrowIfCancellationRequested();

        return new VaultHealthSourceResult(
            RestoreSourceId,
            VaultHealthSourceCompletion.Completed,
            []);
    }

    /// <summary>
    /// Rechecks the independently stored preparation intent when the
    /// authoritative journal cannot be read reliably.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels the independent intent read and its validation.
    /// </param>
    /// <returns>
    /// An incomplete result, retaining a verified unexpected-state finding
    /// when a valid preparation intent independently contradicts admission.
    /// </returns>
    private async Task<VaultHealthSourceResult> ClassifyUnavailableJournalAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            VaultRestorePreparationIntent? preparationIntent =
                await _journalStore.ReadPreparationIntentAsync(
                    cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            if (preparationIntent is null)
            {
                // The journal remains unavailable and no independent intent
                // establishes a verified contradiction.
                return CreateEvidenceUnavailableResult();
            }

            // Reuse the same validated path derivation as normal restore
            // inspection. Do not inspect, repair or adopt derived paths.
            _ = _pathResolver.Resolve(preparationIntent);

            cancellationToken.ThrowIfCancellationRequested();

            // The valid intent contradicts successful admission, while the
            // unreadable journal prevents a complete restore-state assessment.
            return CreateIncompleteResultWithUnexpectedState();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            IsEvidenceUnavailable(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return CreateEvidenceUnavailableResult();
        }
    }

    /// <summary>
    /// Applies the authoritative no-orphan rule after the journal store
    /// cannot establish a valid journal representation.
    /// </summary>
    /// <param name="cancellationToken">
    /// Checks cancellation before and after the synchronous resolver operation.
    /// </param>
    /// <returns>
    /// A verified unexpected-state result when the resolver identifies
    /// unowned entries; otherwise an incomplete evidence-unavailable result.
    /// </returns>
    private VaultHealthSourceResult ClassifyInvalidMetadataUsingNoOrphanRule(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            _pathResolver.EnsureNoOrphanedRestoreArtifacts();

            cancellationToken.ThrowIfCancellationRequested();

            // Invalid journal metadata was observed, but the resolver could
            // not establish a residual unowned artifact. Do not infer corruption.
            return CreateEvidenceUnavailableResult();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return CreateUnexpectedStateResult();
        }
        catch (Exception exception) when (
            IsEvidenceUnavailable(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return CreateEvidenceUnavailableResult();
        }
    }

    /// <summary>
    /// Creates the verified unsafe finding for restore state that remains
    /// after normal shared active-use admission.
    /// </summary>
    /// <returns>
    /// A completed source result requiring the user to stop and investigate.
    /// </returns>
    private static VaultHealthSourceResult CreateUnexpectedStateResult()
    {
        return new VaultHealthSourceResult(
            RestoreSourceId,
            VaultHealthSourceCompletion.Completed,
            [CreateUnexpectedStateFinding()]);
    }

    /// <summary>
    /// Creates an incomplete result while preserving a verified
    /// unexpected-state finding already established by the source.
    /// </summary>
    /// <returns>
    /// An incomplete result containing both the verified finding and
    /// the unverified evidence-unavailable diagnostic.
    /// </returns>
    private static VaultHealthSourceResult
        CreateIncompleteResultWithUnexpectedState()
    {
        return new VaultHealthSourceResult(
            RestoreSourceId,
            VaultHealthSourceCompletion.Incomplete,
            [
                CreateUnexpectedStateFinding(),
                CreateEvidenceUnavailableFinding()
            ]);
    }

    /// <summary>
    /// Creates an incomplete result when restore lifecycle evidence
    /// cannot be read or interpreted reliably.
    /// </summary>
    /// <returns>
    /// An incomplete result with an unverified evidence-unavailable finding.
    /// </returns>
    private static VaultHealthSourceResult CreateEvidenceUnavailableResult()
    {
        return new VaultHealthSourceResult(
            RestoreSourceId,
            VaultHealthSourceCompletion.Incomplete,
            [CreateEvidenceUnavailableFinding()]);
    }

    /// <summary>
    /// Creates the verified unsafe finding for an unexpected restore
    /// lifecycle state.
    /// </summary>
    /// <returns>
    /// A controlled finding requiring the user to stop and investigate.
    /// </returns>
    private static VaultHealthFinding CreateUnexpectedStateFinding()
    {
        return new VaultHealthFinding(
            RestoreSourceId,
            VaultHealthFindingCategory.RestoreLifecycle,
            VaultHealthFindingSeverity.Unsafe,
            VaultHealthEvidenceConfidence.Verified,
            VaultHealthDiagnosticCode.RestoreLifecycleStateUnexpected,
            VaultHealthPresentationId.UnexpectedRestoreLifecycleState,
            VaultHealthGuidanceId.InvestigateRestoreState,
            VaultHealthRecommendedAction.StopAndInvestigate);
    }

    /// <summary>
    /// Creates the unverified finding for unavailable or ambiguous
    /// restore lifecycle evidence.
    /// </summary>
    /// <returns>
    /// An informational finding that does not assert corruption.
    /// </returns>
    private static VaultHealthFinding CreateEvidenceUnavailableFinding()
    {
        return new VaultHealthFinding(
            RestoreSourceId,
            VaultHealthFindingCategory.RestoreLifecycle,
            VaultHealthFindingSeverity.Informational,
            VaultHealthEvidenceConfidence.Unverified,
            VaultHealthDiagnosticCode.RestoreLifecycleEvidenceUnavailable,
            VaultHealthPresentationId.RestoreLifecycleEvidenceUnavailable,
            VaultHealthGuidanceId.InvestigateRestoreState,
            VaultHealthRecommendedAction.SafeToContinue);
    }

    /// <summary>
    /// Determines whether an exception prevents reliable restore
    /// lifecycle evidence from being established.
    /// </summary>
    /// <param name="exception">
    /// The filesystem, serialization, canonical-path or access exception.
    /// </param>
    /// <returns>
    /// True when the source must report incomplete evidence rather than
    /// convert the exception into a corruption finding.
    /// </returns>
    private static bool IsEvidenceUnavailable(
        Exception exception)
    {
        return exception is
            InvalidDataException or
            IOException or
            UnauthorizedAccessException or
            SecurityException or
            ArgumentException or
            NotSupportedException or
            InvalidOperationException;
    }
}
