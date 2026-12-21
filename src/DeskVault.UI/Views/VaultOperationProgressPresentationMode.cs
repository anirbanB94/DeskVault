namespace DeskVault.UI.Views;

/// <summary>
/// Identifies the presentation layout used by the shared vault-operation
/// progress dialog.
/// </summary>
/// <remarks>
/// Standard vault operations retain their existing single-stage and
/// document-count presentation. Health assessment displays a retained
/// history of the health checks that actually execute.
/// </remarks>
public enum VaultOperationProgressPresentationMode
{
    /// <summary>
    /// Displays the standard progress presentation used by backup and restore.
    /// </summary>
    StandardVaultOperation = 0,

    /// <summary>
    /// Displays the health-assessment checklist and current assessment stage.
    /// </summary>
    HealthAssessment = 1
}