using DeskVault.Application.Interfaces;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DeskVault.Infrastructure.Services;

/// <summary>
/// Coordinates shared active-vault use and exclusive whole-vault maintenance
/// across processes using operating-system file handles.
/// </summary>
/// <remarks>
/// Shared owners open the persistent coordination file with compatible
/// read-only access. An exclusive owner opens the same resource without
/// sharing. Windows enforces the shared/exclusive boundary across independent
/// DeskVault processes.
///
/// The final coordination component is opened without following reparse
/// points and is validated through the same handle that owns the lease.
/// The coordination file remains on disk after release; its existence is never
/// treated as evidence of ownership.
/// </remarks>
public sealed partial class VaultMaintenanceCoordinator
    : IVaultMaintenanceCoordinator
{
    private const int ErrorSharingViolation = 32;

    private const int RetryDelayMilliseconds = 100;

    private const uint GenericRead = 0x80000000;

    private const uint FileShareRead = 0x00000001;

    private const uint OpenAlways = 4;

    private const uint FileFlagOpenReparsePoint = 0x00200000;

    private const int ErrorFileNotFound = 2;

    private const int ErrorPathNotFound = 3;

    private const int ErrorAccessDenied = 5;

    private static readonly TimeSpan RetryDelay =
        TimeSpan.FromMilliseconds(
            RetryDelayMilliseconds);

    private readonly VaultMaintenanceLeasePathResolver _leasePathResolver;

    /// <summary>
    /// Initializes the coordinator for the configured vault.
    /// </summary>
    /// <param name="leasePathResolver">
    /// Resolves the persistent vault-maintenance coordination-file path.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The supplied path resolver is null.
    /// </exception>
    public VaultMaintenanceCoordinator(
        VaultMaintenanceLeasePathResolver leasePathResolver)
    {
        ArgumentNullException.ThrowIfNull(leasePathResolver);

        _leasePathResolver = leasePathResolver;
    }

    /// <inheritdoc />
    public async Task<IAsyncDisposable> AcquireSharedAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string leaseFilePath =
            _leasePathResolver.GetPath();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            SafeFileHandle leaseHandle;

            try
            {
                // Shared readers coexist. An exclusive maintenance owner
                // cannot open this resource while any shared handle remains.
                leaseHandle =
                    OpenLeaseHandle(
                        leaseFilePath,
                        exclusive: false);
            }
            catch (IOException exception) when (IsSharingViolation(exception))
            {
                // Exclusive maintenance currently owns the gate. Wait
                // without blocking the calling thread and observe cancellation.
                await Task.Delay(
                    RetryDelay,
                    cancellationToken).ConfigureAwait(false);

                continue;
            }

            // Cancellation must not return a lease acquired immediately
            // before the caller's cancellation was observed.
            if (cancellationToken.IsCancellationRequested)
            {
                leaseHandle.Dispose();

                cancellationToken.ThrowIfCancellationRequested();
            }

            return new VaultMaintenanceLease(
                leaseHandle);
        }
    }

    /// <inheritdoc />
    public async Task<IAsyncDisposable?> TryAcquireExclusiveAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string leaseFilePath =
            _leasePathResolver.GetPath();

        SafeFileHandle leaseHandle;

        try
        {
            // A zero share mode is the exclusive maintenance boundary. The
            // open fails with a sharing violation while any shared or
            // exclusive owner retains its operating-system handle.
            leaseHandle =
                OpenLeaseHandle(
                    leaseFilePath,
                    exclusive: true);
        }
        catch (IOException exception) when (IsSharingViolation(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Expected contention is a normal unsuccessful acquisition.
            // Unexpected I/O and access failures are deliberately not caught.
            return null;
        }

        // Do not grant ownership if cancellation arrived immediately after
        // the operating-system handle was acquired.
        if (cancellationToken.IsCancellationRequested)
        {
            leaseHandle.Dispose();

            cancellationToken.ThrowIfCancellationRequested();
        }

        return new VaultMaintenanceLease(
            leaseHandle);
    }

    /// <summary>
    /// Opens and validates the persistent coordination file through one
    /// operating-system handle.
    /// </summary>
    /// <param name="leaseFilePath">
    /// The expected canonical coordination-file path.
    /// </param>
    /// <param name="exclusive">
    /// True to deny sharing, or false to allow compatible shared readers.
    /// </param>
    /// <returns>
    /// The validated handle that represents maintenance ownership.
    /// </returns>
    /// <exception cref="PlatformNotSupportedException">
    /// The current operating system is not Windows.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// The coordination path is a directory or reparse point.
    /// </exception>
    /// <exception cref="IOException">
    /// The coordination file cannot be safely opened.
    /// </exception>
    private static SafeFileHandle OpenLeaseHandle(
        string leaseFilePath,
        bool exclusive)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Vault maintenance coordination requires Windows file-sharing semantics.");
        }

        string expectedPath =
            Path.GetFullPath(
                leaseFilePath);

        string nativePath =
            ToExtendedLengthPath(
                expectedPath);

        SafeFileHandle leaseHandle =
            CreateFileW(
                nativePath,
                GenericRead,
                exclusive ? 0u : FileShareRead,
                nint.Zero,
                OpenAlways,
                FileFlagOpenReparsePoint,
                nint.Zero);

        if (leaseHandle.IsInvalid)
        {
            int errorCode =
                Marshal.GetLastPInvokeError();

            leaseHandle.Dispose();

            throw CreateOpenFailureException(
                errorCode);
        }

        try
        {
            // Inspect the opened object, not a separate path lookup.
            // This prevents final-component reparse-point redirection.
            string actualPath =
                CanonicalVaultDirectoryResolver.ResolveRegularFilePath(
                    leaseHandle);

            if (!string.Equals(
                    actualPath,
                    expectedPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException(
                    "The vault maintenance coordination handle does not resolve to its expected canonical path.");
            }

            return leaseHandle;
        }
        catch
        {
            leaseHandle.Dispose();

            throw;
        }
    }

    /// <summary>
    /// Converts an absolute Windows path to its extended-length form.
    /// </summary>
    /// <param name="absolutePath">
    /// The absolute path to convert.
    /// </param>
    /// <returns>
    /// The Windows extended-length path.
    /// </returns>
    private static string ToExtendedLengthPath(
        string absolutePath)
    {
        const string extendedPathPrefix = @"\\?\";
        const string extendedUncPathPrefix = @"\\?\UNC\";

        if (absolutePath.StartsWith(
                extendedPathPrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            return absolutePath;
        }

        if (absolutePath.StartsWith(
                @"\\",
                StringComparison.Ordinal))
        {
            return extendedUncPathPrefix +
                   absolutePath[2..];
        }

        return extendedPathPrefix +
               absolutePath;
    }

    /// <summary>
    /// Creates an exception that preserves the native failure code for
    /// coordination-file acquisition.
    /// </summary>
    /// <param name="errorCode">
    /// The Windows error code returned by CreateFileW.
    /// </param>
    /// <returns>
    /// An exception representing the original filesystem failure.
    /// </returns>
    private static Exception CreateOpenFailureException(
        int errorCode)
    {
        var nativeException =
            new Win32Exception(
                errorCode);

        const string message =
            "Unable to open the vault maintenance coordination file safely.";

        return errorCode switch
        {
            ErrorFileNotFound or ErrorPathNotFound =>
                new DirectoryNotFoundException(
                    message,
                    nativeException),

            ErrorAccessDenied =>
                new UnauthorizedAccessException(
                    message,
                    nativeException),

            _ =>
                new IOException(
                    message,
                    nativeException)
        };
    }

    /// <summary>
    /// Determines whether an I/O exception represents the Windows sharing
    /// violation used for shared/exclusive handle contention.
    /// </summary>
    /// <param name="exception">
    /// The filesystem exception raised while opening the coordination file.
    /// </param>
    /// <returns>
    /// True only when the native Windows error code is 32.
    /// </returns>
    private static bool IsSharingViolation(
        IOException exception)
    {
        // Native CreateFile failures carry the Win32 code in the inner
        // exception; FileStream-style HRESULTs are retained for compatibility.
        return
            (exception.HResult & 0xFFFF) == ErrorSharingViolation ||
            exception.InnerException is Win32Exception
            {
                NativeErrorCode: ErrorSharingViolation
            };
    }

    // FILE_FLAG_OPEN_REPARSE_POINT opens the final reparse component itself.
    // OPEN_ALWAYS preserves an existing coordination file and creates it
    // only when the canonical coordination file does not yet exist.
    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "CreateFileW",
        StringMarshalling = StringMarshalling.Utf16,
        SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        nint securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        nint templateFile);

    /// <summary>
    /// Owns one shared or exclusive vault-maintenance file handle.
    /// </summary>
    /// <remarks>
    /// The lease mode is enforced by the sharing flags used when its
    /// underlying handle is opened. Disposing the lease releases that handle.
    /// </remarks>
    private sealed class VaultMaintenanceLease : IAsyncDisposable
    {
        private SafeFileHandle? _leaseHandle;

        /// <summary>
        /// Initializes a lease around an opened coordination handle.
        /// </summary>
        /// <param name="leaseHandle">
        /// The validated handle whose sharing mode represents ownership.
        /// </param>
        public VaultMaintenanceLease(
            SafeFileHandle leaseHandle)
        {
            ArgumentNullException.ThrowIfNull(leaseHandle);

            _leaseHandle = leaseHandle;
        }

        /// <summary>
        /// Releases the operating-system coordination handle.
        /// </summary>
        /// <returns>
        /// A completed value task after the handle has been released.
        /// </returns>
        /// <remarks>
        /// Interlocked exchange ensures repeated disposal releases the
        /// underlying handle at most once.
        /// </remarks>
        public ValueTask DisposeAsync()
        {
            SafeFileHandle? leaseHandle =
                Interlocked.Exchange(
                    ref _leaseHandle,
                    null);

            leaseHandle?.Dispose();

            return ValueTask.CompletedTask;
        }
    }
}
