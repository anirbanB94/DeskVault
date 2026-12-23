using DeskVault.UI.Forms;
using DeskVault.UI.Views;
using System.Reflection;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies the document-view interface exposes only the required document interactions and presentation operations.
/// </summary>
public sealed class DocumentViewContractTests
{
    /// <summary>
    /// Verifies the document-view contract exposes only the required document interaction events.
    /// </summary>
    [Fact]
    public void DocumentView_ExposesOnlyDocumentInteractionEvents()
    {
        // Arrange
        string[] expectedEvents =
        [
            nameof(IDocumentView.OpenExternallyRequested),
            nameof(IDocumentView.DocumentInformationRequested),
            nameof(IDocumentView.RemoveDocumentRequested)
        ];

        // Act
        string[] actualEvents =
            [.. typeof(IDocumentView)
                .GetEvents(
                    BindingFlags.Public |
                    BindingFlags.Instance |
                    BindingFlags.DeclaredOnly)
                .Select(documentEvent => documentEvent.Name)
                .OrderBy(name => name, StringComparer.Ordinal)];

        // Assert
        Assert.Equal(
            expectedEvents.OrderBy(
                name => name,
                StringComparer.Ordinal),
            actualEvents);
    }

    /// <summary>
    /// Verifies the document-view contract exposes only the required document presentation operations.
    /// </summary>
    [Fact]
    public void DocumentView_ExposesOnlyRequiredDocumentPresentationOperations()
    {
        // Arrange
        string[] expectedMethods =
        [
            nameof(IDocumentView.SetDocumentChromeVisible),
            nameof(IDocumentView.ShowDocumentAsync),
            nameof(IDocumentView.ShowUnsupportedPreview),
            nameof(IDocumentView.ShowDocumentInformation),
            nameof(IDocumentView.ConfirmRemoval),
            nameof(IDocumentView.ClearPresentation),
            nameof(IDocumentView.PostToUi),
            nameof(IDocumentView.ShowError)
        ];

        // Act
        string[] actualMethods =
            [.. typeof(IDocumentView)
                .GetMethods(
                    BindingFlags.Public |
                    BindingFlags.Instance |
                    BindingFlags.DeclaredOnly)
                .Where(method => !method.IsSpecialName)
                .Select(method => method.Name)
                .OrderBy(name => name, StringComparer.Ordinal)];

        // Assert
        Assert.Equal(
            expectedMethods.OrderBy(
                name => name,
                StringComparer.Ordinal),
            actualMethods);
    }

    /// <summary>
    /// Verifies the document-information view contract requires separate
    /// processing and KeywordSearch availability values.
    /// </summary>
    [Fact]
    public void ShowDocumentInformation_ExposesIndependentProcessingAndKeywordSearchParameters()
    {
        // Arrange
        System.Reflection.MethodInfo method =
            typeof(IDocumentView).GetMethod(
                nameof(IDocumentView.ShowDocumentInformation)) ??
            throw new InvalidOperationException(
                "The document-information view method was not found.");

        // Act
        string[] parameterNames =
            [.. method.GetParameters()
                .Select(parameter => parameter.Name ?? string.Empty)];

        // Assert
        Assert.Equal(
            [
                "displayName",
                "fileName",
                "fileType",
                "importedAt",
                "processingState",
                "keywordSearchAvailability",
                "sha256Hash",
                "expectedSessionRevision"
            ],
            parameterNames);
    }

    /// <summary>
    /// Verifies the document-view form implements the document-specific view contract.
    /// </summary>
    [Fact]
    public void DocumentViewForm_ImplementsDocumentOnlyContract()
    {
        // Arrange
        Type documentViewType = typeof(IDocumentView);
        Type documentFormType = typeof(DocumentViewForm);

        // Act
        bool implementsDocumentView =
            documentViewType.IsAssignableFrom(documentFormType);

        // Assert
        Assert.True(implementsDocumentView);
    }
}
