namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Represents one immutable, controlled vault-health finding.
/// </summary>
/// <remarks>
/// A finding contains only identifiers and enumerated contract values.
/// It deliberately excludes document content, document identifiers,
/// filesystem paths, raw provider output, exception text and secrets.
///
/// Diagnostic identifiers establish the expected source, category,
/// presentation identifier, guidance identifier and evidence confidence.
/// Verified findings also enforce a minimum recommended action consistent
/// with their severity.
/// </remarks>
public sealed record VaultHealthFinding
{
    /// <summary>
    /// Initializes a new finding using controlled source, category,
    /// severity, confidence, diagnostic, presentation and guidance values.
    /// </summary>
    /// <param name="sourceId">The authoritative source of the finding.</param>
    /// <param name="category">The affected vault-health category.</param>
    /// <param name="severity">The attention severity of the finding.</param>
    /// <param name="evidenceConfidence">The confidence established for the evidence.</param>
    /// <param name="diagnosticCode">The stable diagnostic code.</param>
    /// <param name="presentationId">The controlled presentation identifier.</param>
    /// <param name="guidanceId">The controlled guidance identifier.</param>
    /// <param name="recommendedAction">The controlled recommended action.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when any supplied contract enumeration value is undefined.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when diagnostic metadata is inconsistent or a verified finding
    /// has a recommended action that is too permissive for its severity.
    /// </exception>
    public VaultHealthFinding(
        VaultHealthSourceId sourceId,
        VaultHealthFindingCategory category,
        VaultHealthFindingSeverity severity,
        VaultHealthEvidenceConfidence evidenceConfidence,
        VaultHealthDiagnosticCode diagnosticCode,
        VaultHealthPresentationId presentationId,
        VaultHealthGuidanceId guidanceId,
        VaultHealthRecommendedAction recommendedAction)
    {
        SourceId = ValidateDefinedValue(sourceId, nameof(sourceId));
        Category = ValidateDefinedValue(category, nameof(category));
        Severity = ValidateDefinedValue(severity, nameof(severity));
        EvidenceConfidence = ValidateDefinedValue(
            evidenceConfidence,
            nameof(evidenceConfidence));
        DiagnosticCode = ValidateDefinedValue(
            diagnosticCode,
            nameof(diagnosticCode));
        PresentationId = ValidateDefinedValue(
            presentationId,
            nameof(presentationId));
        GuidanceId = ValidateDefinedValue(guidanceId, nameof(guidanceId));
        RecommendedAction = ValidateDefinedValue(
            recommendedAction,
            nameof(recommendedAction));

        ValidateDiagnosticCombination(
            SourceId,
            Category,
            EvidenceConfidence,
            DiagnosticCode,
            PresentationId,
            GuidanceId);

        ValidateRecommendedAction();
    }

    /// <summary>
    /// Gets the authoritative source that established this finding.
    /// </summary>
    public VaultHealthSourceId SourceId { get; }

    /// <summary>
    /// Gets the affected vault-health category.
    /// </summary>
    public VaultHealthFindingCategory Category { get; }

    /// <summary>
    /// Gets the finding severity.
    /// </summary>
    public VaultHealthFindingSeverity Severity { get; }

    /// <summary>
    /// Gets the confidence established for the finding's evidence.
    /// </summary>
    public VaultHealthEvidenceConfidence EvidenceConfidence { get; }

    /// <summary>
    /// Gets the stable diagnostic identifier.
    /// </summary>
    public VaultHealthDiagnosticCode DiagnosticCode { get; }

    /// <summary>
    /// Gets the identifier used to select an approved presentation description.
    /// </summary>
    public VaultHealthPresentationId PresentationId { get; }

    /// <summary>
    /// Gets the identifier used to select approved user guidance.
    /// </summary>
    public VaultHealthGuidanceId GuidanceId { get; }

    /// <summary>
    /// Gets the controlled action recommended for this finding.
    /// </summary>
    public VaultHealthRecommendedAction RecommendedAction { get; }

    /// <summary>
    /// Validates the metadata associated with a diagnostic code.
    /// </summary>
    /// <param name="sourceId">The supplied authoritative source.</param>
    /// <param name="category">The supplied finding category.</param>
    /// <param name="evidenceConfidence">The supplied evidence confidence.</param>
    /// <param name="diagnosticCode">The supplied diagnostic identifier.</param>
    /// <param name="presentationId">The supplied presentation identifier.</param>
    /// <param name="guidanceId">The supplied guidance identifier.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when a supplied value does not match the diagnostic contract.
    /// </exception>
    private static void ValidateDiagnosticCombination(
        VaultHealthSourceId sourceId,
        VaultHealthFindingCategory category,
        VaultHealthEvidenceConfidence evidenceConfidence,
        VaultHealthDiagnosticCode diagnosticCode,
        VaultHealthPresentationId presentationId,
        VaultHealthGuidanceId guidanceId)
    {
        (
            VaultHealthSourceId SourceId,
            VaultHealthFindingCategory Category,
            VaultHealthPresentationId PresentationId,
            VaultHealthGuidanceId GuidanceId,
            VaultHealthEvidenceConfidence EvidenceConfidence
        ) expected = diagnosticCode switch
        {
            VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed =>
            (
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthPresentationId.DatabaseIntegrityFailure,
                VaultHealthGuidanceId.InvestigateDatabaseIntegrity,
                VaultHealthEvidenceConfidence.Verified
            ),

            VaultHealthDiagnosticCode.DatabaseAccessUnavailable =>
            (
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthPresentationId.DatabaseEvidenceUnavailable,
                VaultHealthGuidanceId.RetryDatabaseAssessment,
                VaultHealthEvidenceConfidence.Verified
            ),

            VaultHealthDiagnosticCode.DatabaseKeyUnavailable =>
            (
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthPresentationId.DatabaseKeyUnavailable,
                VaultHealthGuidanceId.RetryDatabaseAssessment,
                VaultHealthEvidenceConfidence.Verified
            ),

            VaultHealthDiagnosticCode.DatabaseIntegrityCheckIncomplete =>
            (
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthPresentationId.DatabaseEvidenceUnavailable,
                VaultHealthGuidanceId.RetryDatabaseAssessment,
                VaultHealthEvidenceConfidence.Unverified
            ),

            VaultHealthDiagnosticCode.DocumentArtifactMissing =>
            (
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthPresentationId.DocumentArtifactMissing,
                VaultHealthGuidanceId.ReviewDocumentArtifact,
                VaultHealthEvidenceConfidence.Verified
            ),

            VaultHealthDiagnosticCode.DocumentArtifactOrphaned =>
            (
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthPresentationId.DocumentArtifactOrphaned,
                VaultHealthGuidanceId.ReviewDocumentArtifact,
                VaultHealthEvidenceConfidence.Verified
            ),

            VaultHealthDiagnosticCode.DocumentArtifactUnreadable =>
            (
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthPresentationId.DocumentArtifactUnreadable,
                VaultHealthGuidanceId.ReviewDocumentArtifact,
                VaultHealthEvidenceConfidence.Verified
            ),

            VaultHealthDiagnosticCode.DocumentArtifactPathMismatch =>
            (
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthPresentationId.DocumentArtifactPathMismatch,
                VaultHealthGuidanceId.ReviewDocumentArtifact,
                VaultHealthEvidenceConfidence.Verified
            ),

            VaultHealthDiagnosticCode.DocumentArtifactContentMismatch =>
            (
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthPresentationId.DocumentArtifactContentMismatch,
                VaultHealthGuidanceId.ReviewDocumentArtifact,
                VaultHealthEvidenceConfidence.Verified
            ),

            VaultHealthDiagnosticCode.DocumentArtifactUnassociated =>
            (
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthPresentationId.DocumentArtifactUnassociated,
                VaultHealthGuidanceId.PreserveUnverifiedArtifact,
                VaultHealthEvidenceConfidence.Unverified
            ),

            VaultHealthDiagnosticCode.MigrationPlaintextBackupRetained =>
            (
                VaultHealthSourceId.MigrationLifecycle,
                VaultHealthFindingCategory.MigrationLifecycle,
                VaultHealthPresentationId.ResidualPlaintextMigrationBackup,
                VaultHealthGuidanceId.InvestigateMigrationState,
                VaultHealthEvidenceConfidence.Verified
            ),

            VaultHealthDiagnosticCode.MigrationArtifactAmbiguous =>
            (
                VaultHealthSourceId.MigrationLifecycle,
                VaultHealthFindingCategory.MigrationLifecycle,
                VaultHealthPresentationId.AmbiguousMigrationArtifact,
                VaultHealthGuidanceId.InvestigateMigrationState,
                VaultHealthEvidenceConfidence.Unverified
            ),

            VaultHealthDiagnosticCode.RestoreLifecycleStateUnexpected =>
            (
                VaultHealthSourceId.RestoreLifecycle,
                VaultHealthFindingCategory.RestoreLifecycle,
                VaultHealthPresentationId.UnexpectedRestoreLifecycleState,
                VaultHealthGuidanceId.InvestigateRestoreState,
                VaultHealthEvidenceConfidence.Verified
            ),

            VaultHealthDiagnosticCode.RestoreLifecycleEvidenceUnavailable =>
            (
                VaultHealthSourceId.RestoreLifecycle,
                VaultHealthFindingCategory.RestoreLifecycle,
                VaultHealthPresentationId.RestoreLifecycleEvidenceUnavailable,
                VaultHealthGuidanceId.InvestigateRestoreState,
                VaultHealthEvidenceConfidence.Unverified
            ),

            _ => throw new ArgumentOutOfRangeException(
                nameof(diagnosticCode),
                diagnosticCode,
                "The diagnostic code is not supported by the finding contract.")
        };

        if (sourceId != expected.SourceId)
        {
            throw new ArgumentException(
                "The finding source does not match the diagnostic code.",
                nameof(sourceId));
        }

        if (category != expected.Category)
        {
            throw new ArgumentException(
                "The finding category does not match the diagnostic code.",
                nameof(category));
        }

        if (evidenceConfidence != expected.EvidenceConfidence)
        {
            throw new ArgumentException(
                "The evidence confidence does not match the diagnostic code.",
                nameof(evidenceConfidence));
        }

        if (presentationId != expected.PresentationId)
        {
            throw new ArgumentException(
                "The presentation identifier does not match the diagnostic code.",
                nameof(presentationId));
        }

        if (guidanceId != expected.GuidanceId)
        {
            throw new ArgumentException(
                "The guidance identifier does not match the diagnostic code.",
                nameof(guidanceId));
        }
    }

    /// <summary>
    /// Ensures verified severity cannot be paired with overly permissive guidance.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// Thrown when a verified unsafe or warning finding permits an incompatible
    /// recommended action.
    /// </exception>
    private void ValidateRecommendedAction()
    {
        // An unverified observation is not confirmed corruption. Its aggregate
        // recommendation is conservatively raised by the assessment aggregator.
        if (EvidenceConfidence == VaultHealthEvidenceConfidence.Unverified)
        {
            return;
        }

        bool actionIsTooPermissive =
            Severity switch
            {
                VaultHealthFindingSeverity.Unsafe =>
                    RecommendedAction !=
                    VaultHealthRecommendedAction.StopAndInvestigate,

                VaultHealthFindingSeverity.Warning =>
                    RecommendedAction ==
                    VaultHealthRecommendedAction.SafeToContinue,

                _ => false
            };

        if (actionIsTooPermissive)
        {
            throw new ArgumentException(
                "The recommended action is too permissive for the verified finding severity.",
                "recommendedAction");
        }
    }

    /// <summary>
    /// Ensures a contract enumeration contains a defined member.
    /// </summary>
    /// <typeparam name="TEnum">The enumeration type to validate.</typeparam>
    /// <param name="value">The enumeration value to validate.</param>
    /// <param name="parameterName">The constructor parameter name.</param>
    /// <returns>The validated enumeration value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the supplied value is not a defined enumeration member.
    /// </exception>
    private static TEnum ValidateDefinedValue<TEnum>(
        TEnum value,
        string parameterName)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                value,
                "The value must be a defined contract enumeration member.");
        }

        return value;
    }
}
