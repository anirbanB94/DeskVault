using DeskVault.Application.Documents.Commands.ProcessDocument;
using DeskVault.Application.Documents.Exceptions;
using DeskVault.Application.Documents.Processing;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies the Application processing-outcome contract and its safe diagnostic
/// mapping for normal results and processing exceptions.
/// </summary>
public sealed class DocumentProcessingOutcomeMapperTests
{
    /// <summary>
    /// Verifies that a successful handler result produces a success outcome
    /// without diagnostic information.
    /// </summary>
    [Fact]
    public void FromResult_WhenProcessingSucceeds_ReturnsSuccessWithoutDiagnostic()
    {
        // Arrange
        ProcessDocumentResult result =
            new(
                ProcessDocumentResultStatus.Success,
                Guid.NewGuid(),
                "An internal result description must not become presentation text.");

        // Act
        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromResult(result);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.Succeeded,
            outcome.Status);

        Assert.Null(outcome.Diagnostic);
    }

    /// <summary>
    /// Verifies that a missing document record is distinct from processing
    /// failure and receives controlled diagnostic information.
    /// </summary>
    [Fact]
    public void FromResult_WhenDocumentIsNotFound_ReturnsNotFoundWithSafeDiagnostic()
    {
        // Arrange
        const string internalDescription =
            "C:\\vault\\private-document.dvault";

        ProcessDocumentResult result =
            new(
                ProcessDocumentResultStatus.NotFound,
                null,
                internalDescription);

        // Act
        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromResult(result);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.NotFound,
            outcome.Status);

        DocumentProcessingDiagnostic diagnostic =
            Assert.IsType<DocumentProcessingDiagnostic>(
                outcome.Diagnostic);

        Assert.Equal(
            DocumentProcessingDiagnosticCode.DocumentNotFound,
            diagnostic.Code);

        Assert.Equal(
            "The document could not be found for processing.",
            diagnostic.Description);

        Assert.False(
            diagnostic.Description.Contains(
                internalDescription,
                StringComparison.Ordinal));

        Assert.False(
            diagnostic.NextAction.Contains(
                internalDescription,
                StringComparison.Ordinal));
    }

    /// <summary>
    /// Verifies that byte-limit failures use a dedicated diagnostic category
    /// and do not expose configured or attempted byte counts.
    /// </summary>
    [Fact]
    public void FromException_WhenResourceLimitIsExceeded_ReturnsResourceLimitDiagnostic()
    {
        // Arrange
        var exception =
            new DocumentResourceLimitExceededException(
                limitBytes: 1024,
                attemptedBytes: 2048);

        // Act
        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(exception);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.Failed,
            outcome.Status);

        DocumentProcessingDiagnostic diagnostic =
            Assert.IsType<DocumentProcessingDiagnostic>(
                outcome.Diagnostic);

        Assert.Equal(
            DocumentProcessingDiagnosticCode.ResourceLimitExceeded,
            diagnostic.Code);

        Assert.Equal(
            "The document exceeds the configured processing size limit.",
            diagnostic.Description);

        Assert.DoesNotContain("1024", diagnostic.Description);
        Assert.DoesNotContain("2048", diagnostic.Description);
    }

    /// <summary>
    /// Verifies that structural extraction limits have a distinct controlled
    /// diagnostic and do not expose parser-specific resource names.
    /// </summary>
    [Fact]
    public void FromException_WhenStructureLimitIsExceeded_ReturnsStructureLimitDiagnostic()
    {
        // Arrange
        var exception =
            new DocumentStructureLimitExceededException(
                resourceName: "internal-parser-node-name",
                limit: 10,
                attempted: 11);

        // Act
        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(exception);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.Failed,
            outcome.Status);

        DocumentProcessingDiagnostic diagnostic =
            Assert.IsType<DocumentProcessingDiagnostic>(
                outcome.Diagnostic);

        Assert.Equal(
            DocumentProcessingDiagnosticCode.StructureLimitExceeded,
            diagnostic.Code);

        Assert.Equal(
            "The document exceeds a structural limit supported by processing.",
            diagnostic.Description);

        Assert.DoesNotContain(
            "internal-parser-node-name",
            diagnostic.Description);

        Assert.DoesNotContain(
            "internal-parser-node-name",
            diagnostic.NextAction);
    }

    /// <summary>
    /// Verifies that a content-integrity failure is represented by a
    /// controlled diagnostic rather than the exception text.
    /// </summary>
    [Fact]
    public void FromException_WhenContentIntegrityFails_ReturnsIntegrityDiagnostic()
    {
        // Arrange
        var exception =
            new DocumentContentIntegrityException();

        // Act
        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(exception);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.Failed,
            outcome.Status);

        DocumentProcessingDiagnostic diagnostic =
            Assert.IsType<DocumentProcessingDiagnostic>(
                outcome.Diagnostic);

        Assert.Equal(
            DocumentProcessingDiagnosticCode.ContentIntegrityFailure,
            diagnostic.Code);

        Assert.Equal(
            "The document content could not be verified, so processing was not completed.",
            diagnostic.Description);
    }

    /// <summary>
    /// Verifies that a generic NotSupportedException is not misclassified as
    /// an unsupported document format.
    /// </summary>
    [Fact]
    public void FromException_WhenNotSupportedOperationIsRaised_ReturnsSafeGenericFailureDiagnostic()
    {
        // Arrange
        const string sensitiveDetails =
            "C:\\vault\\private-document.dvault; parser=internal-parser";

        var exception =
            new NotSupportedException(sensitiveDetails);

        // Act
        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(exception);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.Failed,
            outcome.Status);

        DocumentProcessingDiagnostic diagnostic =
            Assert.IsType<DocumentProcessingDiagnostic>(
                outcome.Diagnostic);

        Assert.Equal(
            DocumentProcessingDiagnosticCode.ProcessingFailed,
            diagnostic.Code);

        Assert.Equal(
            "The document could not be processed because an unexpected error occurred.",
            diagnostic.Description);

        Assert.DoesNotContain(
            sensitiveDetails,
            diagnostic.Description);

        Assert.DoesNotContain(
            sensitiveDetails,
            diagnostic.NextAction);

        Assert.DoesNotContain(
            "internal-parser",
            diagnostic.Description);
    }

    /// <summary>
    /// Verifies that cancellation is classified separately from failure and
    /// produces a cancellation diagnostic.
    /// </summary>
    [Fact]
    public void FromException_WhenProcessingIsCancelled_ReturnsCancelledOutcome()
    {
        // Arrange
        const string sensitiveDetails =
            "C:\\vault\\private-document.dvault; internal cancellation details";

        var exception =
            new OperationCanceledException(sensitiveDetails);

        // Act
        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(exception);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.Cancelled,
            outcome.Status);

        DocumentProcessingDiagnostic diagnostic =
            Assert.IsType<DocumentProcessingDiagnostic>(
                outcome.Diagnostic);

        Assert.Equal(
            DocumentProcessingDiagnosticCode.ProcessingCancelled,
            diagnostic.Code);

        Assert.Equal(
            "Document processing was cancelled.",
            diagnostic.Description);

        Assert.False(
            diagnostic.Description.Contains(
                sensitiveDetails,
                StringComparison.Ordinal));
    }

    /// <summary>
    /// Verifies that a stale processing generation is classified as
    /// superseded rather than as the current document's failure.
    /// </summary>
    [Fact]
    public void FromException_WhenProcessingAttemptIsStale_ReturnsSupersededOutcome()
    {
        // Arrange
        Guid documentId =
            Guid.Parse("7f7a1455-9110-4ad1-88a7-5fe6ba3f9981");

        var exception =
            new DocumentStaleProcessingGenerationException(
                documentId,
                processingGeneration: 4,
                currentGeneration: 5);

        // Act
        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(exception);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.Superseded,
            outcome.Status);

        DocumentProcessingDiagnostic diagnostic =
            Assert.IsType<DocumentProcessingDiagnostic>(
                outcome.Diagnostic);

        Assert.Equal(
            DocumentProcessingDiagnosticCode.ProcessingSuperseded,
            diagnostic.Code);

        Assert.Equal(
            "This processing attempt was superseded by a newer attempt.",
            diagnostic.Description);

        Assert.False(
            diagnostic.Description.Contains(
                documentId.ToString(),
                StringComparison.Ordinal));

        Assert.False(
            diagnostic.NextAction.Contains(
                documentId.ToString(),
                StringComparison.Ordinal));
    }

    /// <summary>
    /// Verifies that an unexpected exception produces a safe generic
    /// diagnostic without exposing its message or implementation details.
    /// </summary>
    [Fact]
    public void FromException_WhenUnexpectedFailureOccurs_ReturnsSafeGenericDiagnostic()
    {
        // Arrange
        const string sensitiveDetails =
            "C:\\vault\\private-document.dvault; plaintext=secret-value; key=protected-key";

        var exception =
            new InvalidOperationException(sensitiveDetails);

        // Act
        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(exception);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.Failed,
            outcome.Status);

        DocumentProcessingDiagnostic diagnostic =
            Assert.IsType<DocumentProcessingDiagnostic>(
                outcome.Diagnostic);

        Assert.Equal(
            DocumentProcessingDiagnosticCode.ProcessingFailed,
            diagnostic.Code);

        Assert.Equal(
            "The document could not be processed because an unexpected error occurred.",
            diagnostic.Description);

        Assert.False(
            diagnostic.Description.Contains(
                sensitiveDetails,
                StringComparison.Ordinal));

        Assert.False(
            diagnostic.NextAction.Contains(
                sensitiveDetails,
                StringComparison.Ordinal));

        Assert.DoesNotContain("plaintext", diagnostic.Description);
        Assert.DoesNotContain("protected-key", diagnostic.Description);
    }

    /// <summary>
    /// Verifies that a missing backing file is not confused with a missing
    /// document record returned by the processing handler.
    /// </summary>
    [Fact]
    public void FromException_WhenBackingFileIsMissing_ReturnsProcessingFailure()
    {
        // Arrange
        var exception =
            new FileNotFoundException(
                "C:\\vault\\internal-storage-path\\private-document.dvault");

        // Act
        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(exception);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.Failed,
            outcome.Status);

        DocumentProcessingDiagnostic diagnostic =
            Assert.IsType<DocumentProcessingDiagnostic>(
                outcome.Diagnostic);

        Assert.Equal(
            DocumentProcessingDiagnosticCode.ProcessingFailed,
            diagnostic.Code);

        Assert.DoesNotContain(
            "internal-storage-path",
            diagnostic.Description);
    }

    /// <summary>
    /// Verifies that a null processing result is rejected by the mapper.
    /// </summary>
    [Fact]
    public void FromResult_WhenResultIsNull_ThrowsArgumentNullException()
    {
        // Act
        ArgumentNullException exception =
            Assert.Throws<ArgumentNullException>(
                () =>
                    DocumentProcessingOutcomeMapper.FromResult(null!));

        // Assert
        Assert.Equal(
            "result",
            exception.ParamName);
    }

    /// <summary>
    /// Verifies that a null exception is rejected by the mapper.
    /// </summary>
    [Fact]
    public void FromException_WhenExceptionIsNull_ThrowsArgumentNullException()
    {
        // Act
        ArgumentNullException exception =
            Assert.Throws<ArgumentNullException>(
                () =>
                    DocumentProcessingOutcomeMapper.FromException(null!));

        // Assert
        Assert.Equal(
            "exception",
            exception.ParamName);
    }

    /// <summary>
    /// Verifies that outcome statuses retain their stable numeric identifiers.
    /// </summary>
    [Fact]
    public void OutcomeStatus_UsesStableNumericIdentifiers()
    {
        // Arrange
        int[] expectedValues =
        [
            1,
            2,
            3,
            4,
            5
        ];

        // Act
        int[] actualValues =
        [
            (int)DocumentProcessingOutcomeStatus.Succeeded,
            (int)DocumentProcessingOutcomeStatus.NotFound,
            (int)DocumentProcessingOutcomeStatus.Failed,
            (int)DocumentProcessingOutcomeStatus.Cancelled,
            (int)DocumentProcessingOutcomeStatus.Superseded
        ];

        // Assert
        Assert.Equal(
            expectedValues,
            actualValues);
    }

    /// <summary>
    /// Verifies that diagnostic codes retain their stable numeric identifiers.
    /// </summary>
    [Fact]
    public void DiagnosticCode_UsesStableNumericIdentifiers()
    {
        // Arrange
        int[] expectedValues =
        [
            1,
            2,
            3,
            4,
            5,
            6,
            7
        ];

        // Act
        int[] actualValues =
        [
            (int)DocumentProcessingDiagnosticCode.DocumentNotFound,
            (int)DocumentProcessingDiagnosticCode.ResourceLimitExceeded,
            (int)DocumentProcessingDiagnosticCode.StructureLimitExceeded,
            (int)DocumentProcessingDiagnosticCode.ContentIntegrityFailure,
            (int)DocumentProcessingDiagnosticCode.ProcessingFailed,
            (int)DocumentProcessingDiagnosticCode.ProcessingCancelled,
            (int)DocumentProcessingDiagnosticCode.ProcessingSuperseded
        ];

        // Assert
        Assert.Equal(
            expectedValues,
            actualValues);
    }

    /// <summary>
    /// Verifies that document-processing diagnostics expose no public constructor.
    /// </summary>
    [Fact]
    public void DocumentProcessingDiagnostic_HasNoPublicConstructor()
    {
        // Assert
        Assert.Empty(
            typeof(DocumentProcessingDiagnostic).GetConstructors());
    }

    /// <summary>
    /// Verifies that document-processing outcomes expose no public constructor.
    /// </summary>
    [Fact]
    public void DocumentProcessingOutcome_HasNoPublicConstructor()
    {
        // Assert
        Assert.Empty(
            typeof(DocumentProcessingOutcome).GetConstructors());
    }
}
