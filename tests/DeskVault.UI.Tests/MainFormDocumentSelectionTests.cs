using DeskVault.UI.Forms;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Views;
using Moq;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies document-grid selection preservation, clearing, and user-versus-programmatic selection behavior.
/// </summary>
public sealed class MainFormDocumentSelectionTests
{
    /// <summary>
    /// Provides a stable UTC import timestamp for document-list test items.
    /// </summary>
    private static readonly DateTimeOffset ImportedAt =
        new(2026, 11, 18, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Verifies refreshing the document list preserves the previously selected document when it remains available.
    /// </summary>
    [Fact]
    public void ShowDocuments_WhenPreviouslySelectedDocumentRemainsAvailable_PreservesSelection()
    {
        // Arrange
        using MainForm form = CreateMainForm();

        DocumentListItem first =
            CreateDocument("first.txt");

        DocumentListItem selected =
            CreateDocument("selected.md");

        DocumentListItem third =
            CreateDocument("third.csv");

        form.ShowDocuments(
        [
            first,
            selected
        ]);

        form.SetSelectedDocumentId(selected.Id);

        // Act
        form.ShowDocuments(
        [
            third,
            selected,
            first
        ]);

        // Assert
        DataGridView grid = GetDocumentGrid(form);

        Assert.Equal(
            selected.Id,
            form.SelectedDocumentId);

        Assert.Single(grid.SelectedRows);

        Assert.True(
            grid.Rows[1].Selected);

        Assert.Same(
            grid.Rows[1].Cells[0],
            grid.CurrentCell);

        form.Close();
    }

    /// <summary>
    /// Verifies refreshing the document list clears selection and the current cell when the selected document is removed.
    /// </summary>
    [Fact]
    public void ShowDocuments_WhenPreviouslySelectedDocumentIsRemoved_ClearsSelectionAndCurrentCell()
    {
        // Arrange
        using MainForm form = CreateMainForm();

        DocumentListItem first =
            CreateDocument("first.txt");

        DocumentListItem removed =
            CreateDocument("removed.md");

        form.ShowDocuments(
        [
            first,
            removed
        ]);

        form.SetSelectedDocumentId(removed.Id);

        // Act
        form.ShowDocuments(
        [
            first
        ]);

        // Assert
        AssertSelectionCleared(form);

        form.Close();
    }

    /// <summary>
    /// Verifies the first document is selected when the list is populated without a previous selection.
    /// </summary>
    [Fact]
    public void ShowDocuments_WhenNoPreviousSelectionExists_SelectsFirstDocument()
    {
        // Arrange
        using MainForm form = CreateMainForm();

        DocumentListItem first =
            CreateDocument("first.txt");

        DocumentListItem second =
            CreateDocument("second.md");

        // Act
        form.ShowDocuments(
        [
            first,
            second
        ]);

        // Assert
        DataGridView grid = GetDocumentGrid(form);

        Assert.Equal(
            first.Id,
            form.SelectedDocumentId);

        Assert.Single(grid.SelectedRows);

        Assert.True(
            grid.Rows[0].Selected);

        Assert.Same(
            grid.Rows[0].Cells[0],
            grid.CurrentCell);

        form.Close();
    }

    /// <summary>
    /// Verifies an empty document result clears the selected row, current cell, and selected document identity.
    /// </summary>
    [Fact]
    public void ShowDocuments_WhenResultIsEmpty_ClearsSelectionAndCurrentCell()
    {
        // Arrange
        using MainForm form = CreateMainForm();

        DocumentListItem selected =
            CreateDocument("selected.txt");

        form.ShowDocuments(
        [
            selected
        ]);

        form.SetSelectedDocumentId(selected.Id);

        // Act
        form.ShowDocuments([]);

        // Assert
        AssertSelectionCleared(form);

        form.Close();
    }

    /// <summary>
    /// Verifies setting the selected document identity to null clears the grid selection and current cell.
    /// </summary>
    [Fact]
    public void SetSelectedDocumentId_WhenNull_ClearsSelectionAndCurrentCell()
    {
        // Arrange
        using MainForm form = CreateMainForm();

        DocumentListItem document =
            CreateDocument("selected.txt");

        form.ShowDocuments([document]);

        // Act
        form.SetSelectedDocumentId(null);

        // Assert
        AssertSelectionCleared(form);

        form.Close();
    }

    /// <summary>
    /// Verifies selecting a document identity absent from the current grid clears the stale selection.
    /// </summary>
    [Fact]
    public void SetSelectedDocumentId_WhenDocumentDoesNotExist_ClearsStaleSelection()
    {
        // Arrange
        using MainForm form = CreateMainForm();

        DocumentListItem document =
            CreateDocument("selected.txt");

        form.ShowDocuments([document]);

        Guid missingDocumentId = Guid.NewGuid();

        // Act
        form.SetSelectedDocumentId(missingDocumentId);

        // Assert
        AssertSelectionCleared(form);

        form.Close();
    }

    /// <summary>
    /// Verifies selecting an available document identity selects its corresponding row and current cell.
    /// </summary>
    [Fact]
    public void SetSelectedDocumentId_WhenDocumentExists_SelectsCorrectRowAndCurrentCell()
    {
        // Arrange
        using MainForm form = CreateMainForm();

        DocumentListItem first =
            CreateDocument("first.txt");

        DocumentListItem selected =
            CreateDocument("selected.md");

        DocumentListItem third =
            CreateDocument("third.csv");

        form.ShowDocuments(
        [
            first,
            selected,
            third
        ]);

        // Act
        form.SetSelectedDocumentId(selected.Id);

        // Assert
        DataGridView grid = GetDocumentGrid(form);

        Assert.Equal(
            selected.Id,
            form.SelectedDocumentId);

        Assert.Single(grid.SelectedRows);

        Assert.True(
            grid.Rows[1].Selected);

        Assert.Same(
            grid.Rows[1].Cells[0],
            grid.CurrentCell);

        form.Close();
    }

    /// <summary>
    /// Verifies an available search-result document can be selected in the document grid.
    /// </summary>
    [Fact]
    public void SetSelectedDocumentId_WhenSearchResultExists_SelectsCorrectRowAndCurrentCell()
    {
        // Arrange
        using MainForm form = CreateMainForm();

        var searchResult =
            new SearchResultListItem(
                Guid.NewGuid(),
                "Security Policy",
                "security-policy.md",
                "Security policy matching content.",
                1);

        form.ShowSearchResults(
        [
            searchResult
        ]);

        // Act
        form.SetSelectedDocumentId(
            searchResult.DocumentId);

        // Assert
        DataGridView grid = GetDocumentGrid(form);

        Assert.Equal(
            searchResult.DocumentId,
            form.SelectedDocumentId);

        Assert.Single(grid.SelectedRows);

        Assert.True(
            grid.Rows[0].Selected);

        Assert.Same(
            grid.Rows[0].Cells[0],
            grid.CurrentCell);

        form.Close();
    }

    /// <summary>
    /// Verifies programmatic selection updates suppress user-selection notifications while an actual user selection raises them.
    /// </summary>
    [Fact]
    public void ProgrammaticSelectionChanges_DoNotRaiseSelectionEvents_ButUserSelectionDoes()
    {
        // Arrange
        using MainForm form = CreateMainForm();

        DocumentListItem first =
            CreateDocument("first.txt");

        DocumentListItem second =
            CreateDocument("second.md");

        DocumentListItem third =
            CreateDocument("third.csv");

        form.ShowDocuments(
        [
            first,
            second,
            third
        ]);

        int selectionChangedCount = 0;

        form.DocumentSelectionChanged +=
            (_, _) => selectionChangedCount++;

        // Act: Refresh and programmatic selection changes.
        form.ShowDocuments(
        [
            second,
            first,
            third
        ]);

        form.SetSelectedDocumentId(third.Id);
        form.SetSelectedDocumentId(null);
        form.SetSelectedDocumentId(second.Id);

        // Assert: No programmatic selection action was raised.
        Assert.Equal(
            0,
            selectionChangedCount);

        // Act: Simulate an actual user changing the current row.
        DataGridView grid = GetDocumentGrid(form);

        grid.CurrentCell =
            grid.Rows[1].Cells[0];

        // Assert: A user-driven selection change remains observable.
        Assert.True(
            selectionChangedCount > 0);

        Assert.Equal(
            first.Id,
            form.SelectedDocumentId);

        form.Close();
    }

    /// <summary>
    /// Verifies that the document list presents processing and KeywordSearch
    /// availability independently while preserving the selected document.
    /// </summary>
    [Fact]
    public void ShowDocuments_WithIndependentProcessingAndKeywordSearchStates_UsesSeparateColumnsAndPreservesSelection()
    {
        // Arrange
        using MainForm form = CreateMainForm();

        DocumentListItem document =
            CreateDocument("report.txt") with
            {
                ProcessingState = "Failed",
                KeywordSearchAvailability = "Available"
            };

        // Act
        form.ShowDocuments([document]);

        DataGridView grid =
            GetDocumentGrid(form);

        // Assert
        DataGridViewColumn processingColumn =
            Assert.IsType<DataGridViewTextBoxColumn>(
                grid.Columns["documentProcessingStateColumn"]);

        DataGridViewColumn keywordSearchColumn =
            Assert.IsType<DataGridViewTextBoxColumn>(
                grid.Columns["documentKeywordSearchAvailabilityColumn"]);

        Assert.Equal(
            "Processing",
            processingColumn.HeaderText);

        Assert.Equal(
            "Keyword Search",
            keywordSearchColumn.HeaderText);

        Assert.Equal(
            nameof(DocumentListItem.ProcessingState),
            processingColumn.DataPropertyName);

        Assert.Equal(
            nameof(DocumentListItem.KeywordSearchAvailability),
            keywordSearchColumn.DataPropertyName);

        Assert.Equal(
            "Failed",
            Convert.ToString(
                grid.Rows[0].Cells[processingColumn.Index].Value));

        Assert.Equal(
            "Available",
            Convert.ToString(
                grid.Rows[0].Cells[keywordSearchColumn.Index].Value));

        Assert.DoesNotContain(
            "Status",
            grid.Columns
                .Cast<DataGridViewColumn>()
                .Select(column => column.HeaderText));

        Assert.Equal(
            document.Id,
            form.SelectedDocumentId);

        form.Close();
    }
    /// <summary>
    /// Creates the main form using the shared test factory and a mocked session-bound dialog coordinator.
    /// </summary>
    /// <returns>A main form configured for document-selection tests.</returns>
    private static MainForm CreateMainForm()
    {
        return MainFormDialogTests.CreateMainForm(
            new Mock<ISessionBoundDialogCoordinator>().Object);
    }

    /// <summary>
    /// Creates a document-list item with a generated identity and the stable test import timestamp.
    /// </summary>
    /// <param name="fileName">The filename assigned to the document-list item.</param>
    /// <returns>A document-list item suitable for grid selection tests.</returns>
    private static DocumentListItem CreateDocument(
        string fileName)
    {
        string extension =
            Path.GetExtension(fileName)
                .TrimStart('.')
                .ToUpperInvariant();

        return new DocumentListItem(
            Guid.NewGuid(),
            fileName,
            extension,
            ImportedAt,
            "Ready");
    }

    /// <summary>
    /// Gets the document grid hosted by the main form.
    /// </summary>
    /// <param name="form">The main form containing the document grid.</param>
    /// <returns>The document grid control.</returns>
    private static DataGridView GetDocumentGrid(
        MainForm form)
    {
        return Assert.IsType<DataGridView>(
            Assert.Single(
                form.Controls.Find(
                    "documentGridView",
                    true)));
    }

    /// <summary>
    /// Verifies the document grid has no selected rows or current cell and the form has no selected document identity.
    /// </summary>
    /// <param name="form">The main form whose document selection is inspected.</param>
    private static void AssertSelectionCleared(
        MainForm form)
    {
        // Arrange
        DataGridView grid =
            GetDocumentGrid(form);

        // Assert
        Assert.Empty(grid.SelectedRows);
        Assert.Null(grid.CurrentCell);
        Assert.Null(form.SelectedDocumentId);
    }
}
