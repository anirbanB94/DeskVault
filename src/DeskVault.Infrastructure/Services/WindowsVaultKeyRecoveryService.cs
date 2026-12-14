using DeskVault.Infrastructure.Backup;
using DeskVault.Shared.Extensions;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Services;

/// <summary>
/// Recovers the existing document-encryption and database-encryption keys
/// from their protected backup components under the current Windows DPAPI
/// CurrentUser security context.
/// </summary>
/// <remarks>
/// This service is recovery-only. It does not provision keys, modify canonical
/// key files, or publish recovered material as authoritative vault state.
///
/// Both protected artifacts must match their manifest descriptors, and both
/// decoded keys must match their declared purpose, identity and version.
/// Neither key is returned unless the complete pair passes validation.
///
/// Plaintext payloads, temporary protected-artifact copies and any recovered
/// key material that is not transferred to the result are cleared before
/// the operation returns or throws.
/// </remarks>
public sealed class WindowsVaultKeyRecoveryService : IVaultKeyRecoveryService
{
    private readonly Func<byte[], byte[]> _unprotect;
    private readonly ILogger<WindowsVaultKeyRecoveryService> _logger;

    /// <summary>
    /// Creates a recovery service that uses Windows DPAPI with the
    /// CurrentUser protection scope.
    /// </summary>
    /// <param name="logger">
    /// The logger used for safe recovery diagnostics.
    /// </param>
    public WindowsVaultKeyRecoveryService(
        ILogger<WindowsVaultKeyRecoveryService> logger)
        : this(
            UnprotectForCurrentUser,
            logger)
    {
    }

    /// <summary>
    /// Creates a recovery service with an injectable unprotection operation.
    /// </summary>
    /// <param name="unprotect">
    /// The operation used to unprotect a protected key artifact.
    /// </param>
    /// <param name="logger">
    /// The optional logger used by tests.
    /// </param>
    /// <remarks>
    /// This constructor is internal so production callers cannot replace
    /// the required Windows DPAPI CurrentUser protection boundary.
    /// </remarks>
    internal WindowsVaultKeyRecoveryService(
        Func<byte[], byte[]> unprotect,
        ILogger<WindowsVaultKeyRecoveryService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(unprotect);

        _unprotect = unprotect;
        _logger = logger
            ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<
                WindowsVaultKeyRecoveryService>.Instance;
    }

    /// <inheritdoc />
    public VaultKeyRecoveryMaterial Recover(
        VaultBackupManifest manifest,
        ReadOnlyMemory<byte> protectedDocumentKeyArtifact,
        ReadOnlyMemory<byte> protectedDatabaseKeyArtifact,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        cancellationToken.ThrowIfCancellationRequested();

        byte[]? documentArtifactCopy = null;
        byte[]? databaseArtifactCopy = null;
        byte[]? documentPayload = null;
        byte[]? databasePayload = null;

        EncryptionKeyMaterial? documentKey = null;
        EncryptionKeyMaterial? databaseKey = null;
        VaultKeyRecoveryMaterial? recoveryMaterial = null;

        try
        {
            _logger.LogInformation(
                LogMessages.VaultKeyRecoveryStarted);

            VaultBackupManifestValidator.Validate(
                manifest);

            // Snapshot each caller-owned input once. Integrity validation and
            // DPAPI unprotection must operate on the exact same bytes to avoid
            // a caller changing an input between those two operations.
            documentArtifactCopy =
                protectedDocumentKeyArtifact.ToArray();

            databaseArtifactCopy =
                protectedDatabaseKeyArtifact.ToArray();

            VaultBackupComponentDescriptor documentDescriptor =
                GetRequiredComponent(
                    manifest,
                    VaultBackupComponentKind.DocumentEncryptionKeyRecovery);

            VaultBackupComponentDescriptor databaseDescriptor =
                GetRequiredComponent(
                    manifest,
                    VaultBackupComponentKind.DatabaseEncryptionKeyRecovery);

            ValidateProtectedArtifact(
                documentArtifactCopy,
                documentDescriptor);

            ValidateProtectedArtifact(
                databaseArtifactCopy,
                databaseDescriptor);

            cancellationToken.ThrowIfCancellationRequested();

            documentPayload =
                UnprotectProtectedKeyArtifact(
                    documentArtifactCopy,
                    keyPurpose: "document");

            cancellationToken.ThrowIfCancellationRequested();

            documentKey =
                ProtectedEncryptionKeyPayload.Decode(
                    documentPayload,
                    documentArtifactCopy,
                    EncryptionKeyPurpose.Document);

            ValidateRecoveredKey(
                documentKey,
                documentDescriptor);

            cancellationToken.ThrowIfCancellationRequested();

            databasePayload =
                UnprotectProtectedKeyArtifact(
                    databaseArtifactCopy,
                    keyPurpose: "database");

            cancellationToken.ThrowIfCancellationRequested();

            databaseKey =
                ProtectedEncryptionKeyPayload.Decode(
                    databasePayload,
                    databaseArtifactCopy,
                    EncryptionKeyPurpose.Database);

            ValidateRecoveredKey(
                databaseKey,
                databaseDescriptor);

            // Recompute the vault identity from the recovered keys instead
            // of relying only on the identities declared in the manifest.
            string recoveredVaultIdentity =
                VaultBackupIdentity.Create(
                    documentKey.KeyId,
                    databaseKey.KeyId);

            if (!string.Equals(
                    manifest.VaultIdentity,
                    recoveredVaultIdentity,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new CryptographicException(
                    "The recovered encryption keys do not match the declared vault identity.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            // The result constructor also verifies distinct key identities,
            // independently owned buffers and distinct underlying key bytes.
            recoveryMaterial =
                new VaultKeyRecoveryMaterial(
                    documentKey,
                    databaseKey);

            _logger.LogInformation(
                LogMessages.VaultKeyRecoveryCompleted);

            // The result now owns both buffers. Transfer ownership only
            // after all validation and completion logging have succeeded.
            VaultKeyRecoveryMaterial result =
                recoveryMaterial;

            recoveryMaterial = null;
            documentKey = null;
            databaseKey = null;

            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.VaultKeyRecoveryFailure,
                LogMessages.VaultKeyRecoveryFailed,
                exception);

            throw;
        }
        finally
        {
            // If result publication did not complete, dispose any result
            // that already took ownership of the recovered key buffers.
            recoveryMaterial?.Dispose();

            ClearBuffer(documentArtifactCopy);
            ClearBuffer(databaseArtifactCopy);
            ClearBuffer(documentPayload);
            ClearBuffer(databasePayload);

            if (documentKey is not null)
            {
                ClearBuffer(
                    documentKey.KeyBytes);
            }

            if (databaseKey is not null)
            {
                ClearBuffer(
                    databaseKey.KeyBytes);
            }
        }
    }

    /// <summary>
    /// Unprotects one protected key artifact and classifies failures raised
    /// by the unprotection boundary separately from later key-payload validation.
    /// </summary>
    /// <param name="protectedArtifact">
    /// The validated protected artifact bytes.
    /// </param>
    /// <param name="keyPurpose">
    /// The controlled key-purpose label used in the safe exception message.
    /// </param>
    /// <returns>
    /// The unprotected key payload, owned by the calling recovery operation.
    /// </returns>
    /// <exception cref="VaultKeyRecoveryPrerequisiteUnavailableException">
    /// Thrown when the supported unprotection operation fails or returns no payload.
    /// </exception>
    private byte[] UnprotectProtectedKeyArtifact(
        byte[] protectedArtifact,
        string keyPurpose)
    {
        ArgumentNullException.ThrowIfNull(
            protectedArtifact);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            keyPurpose);

        try
        {
            return _unprotect(protectedArtifact)
                ?? throw new CryptographicException(
                    $"The protected {keyPurpose} encryption key could not be unprotected.");
        }
        catch (CryptographicException exception)
        {
            // Only failures from the actual unprotection delegate receive this
            // classification. Decode, metadata and vault-identity failures remain
            // ordinary CryptographicException failures.
            throw new VaultKeyRecoveryPrerequisiteUnavailableException(
                $"The protected {keyPurpose} encryption key could not be recovered under the current Windows user context.",
                exception);
        }
    }

    /// <summary>
    /// Unprotects an artifact using the only supported recovery scope.
    /// </summary>
    /// <param name="protectedArtifact">
    /// The protected artifact bytes.
    /// </param>
    /// <returns>
    /// The plaintext payload returned by Windows DPAPI.
    /// </returns>
    private static byte[] UnprotectForCurrentUser(
        byte[] protectedArtifact)
    {
        return ProtectedData.Unprotect(
            protectedArtifact,
            optionalEntropy: null,
            DataProtectionScope.CurrentUser);
    }

    /// <summary>
    /// Gets the single manifest descriptor for a required key-recovery component.
    /// </summary>
    /// <param name="manifest">
    /// The structurally validated backup manifest.
    /// </param>
    /// <param name="componentKind">
    /// The required key-recovery component kind.
    /// </param>
    /// <returns>
    /// The corresponding key-recovery component descriptor.
    /// </returns>
    private static VaultBackupComponentDescriptor GetRequiredComponent(
        VaultBackupManifest manifest,
        VaultBackupComponentKind componentKind)
    {
        // Manifest validation guarantees exactly one component of each
        // required key-recovery kind before this lookup is performed.
        return manifest.Components.Single(
            component => component.Kind == componentKind);
    }

    /// <summary>
    /// Verifies that supplied protected bytes match their declared component
    /// size and SHA-256 digest.
    /// </summary>
    /// <param name="protectedArtifact">
    /// The local snapshot of the protected artifact.
    /// </param>
    /// <param name="descriptor">
    /// The corresponding manifest component descriptor.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The protected artifact does not match its declared size or digest.
    /// </exception>
    private static void ValidateProtectedArtifact(
        byte[] protectedArtifact,
        VaultBackupComponentDescriptor descriptor)
    {
        if (protectedArtifact.LongLength != descriptor.SizeBytes)
        {
            throw new InvalidDataException(
                "A protected key-recovery component does not match its declared size.");
        }

        byte[] expectedDigest =
            Convert.FromHexString(
                descriptor.Sha256);

        byte[] actualDigest =
            SHA256.HashData(
                protectedArtifact);

        try
        {
            if (!CryptographicOperations.FixedTimeEquals(
                    expectedDigest,
                    actualDigest))
            {
                throw new InvalidDataException(
                    "A protected key-recovery component does not match its declared digest.");
            }
        }
        finally
        {
            ClearBuffer(expectedDigest);
            ClearBuffer(actualDigest);
        }
    }

    /// <summary>
    /// Verifies that decoded key metadata agrees with the corresponding
    /// manifest component descriptor.
    /// </summary>
    /// <param name="keyMaterial">
    /// The key material decoded from the protected artifact.
    /// </param>
    /// <param name="descriptor">
    /// The corresponding manifest component descriptor.
    /// </param>
    /// <exception cref="CryptographicException">
    /// The decoded key identity or version differs from the manifest.
    /// </exception>
    private static void ValidateRecoveredKey(
        EncryptionKeyMaterial keyMaterial,
        VaultBackupComponentDescriptor descriptor)
    {
        if (descriptor.KeyId != keyMaterial.KeyId
            || descriptor.KeyVersion != keyMaterial.KeyVersion)
        {
            throw new CryptographicException(
                "The recovered encryption key metadata does not match its manifest descriptor.");
        }
    }

    /// <summary>
    /// Clears an owned byte buffer when it is present.
    /// </summary>
    /// <param name="buffer">
    /// The buffer to clear.
    /// </param>
    private static void ClearBuffer(
        byte[]? buffer)
    {
        if (buffer is not null)
        {
            CryptographicOperations.ZeroMemory(
                buffer);
        }
    }
}
