using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.UI.Mappers;
using DeskVault.UI.Resources;

namespace DeskVault.UI.Forms;

/// <summary>
/// Provides the document-selection interaction for adding documents to a workspace.
/// </summary>
public partial class WorkspaceDocumentPickerDialog : Form
{
    /// <summary>
    /// Contains the Application document-list results displayed by the dialog.
    /// </summary>
    private readonly IReadOnlyList<ListDocumentResult> _documents;
    /// <summary>
    /// Contains the document identifiers already belonging to the workspace.
    /// </summary>
    private readonly HashSet<Guid> _workspaceDocumentIds;

    /// <summary>
    /// Initializes the workspace document picker.
    /// </summary>
    public WorkspaceDocumentPickerDialog(
        IReadOnlyList<ListDocumentResult> documents,
        IEnumerable<Guid> workspaceDocumentIds)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(workspaceDocumentIds);

        _documents = documents;
        _workspaceDocumentIds = [.. workspaceDocumentIds];

        InitializeComponent();

        addButton.Click += OnAddButtonClick;
        searchTextBox.TextChanged += OnSearchTextChanged;
        fileTypeComboBox.SelectedIndexChanged += OnFilterChanged;
        documentListView.Resize += OnDocumentListViewResize;

        LoadDocumentList();
        UpdateColumnWidths();
    }

    /// <summary>
    /// Gets the document identifiers accepted by the user.
    /// </summary>
    public IReadOnlyList<Guid> SelectedDocumentIds { get; private set; } = [];

    /// <summary>
    /// Loads available document types and the initial document list.
    /// </summary>
    private void LoadDocumentList()
    {
        fileTypeComboBox.Items.Clear();
        fileTypeComboBox.Items.Add(
            UiMessages.AllDocumentTypes);

        IEnumerable<ListDocumentResult> availableDocuments =
            _documents.Where(document =>
                !_workspaceDocumentIds.Contains(document.Id));

        IEnumerable<string> fileTypes =
            availableDocuments
                .Select(document => Path.GetExtension(document.FileName))
                .Where(extension => !string.IsNullOrWhiteSpace(extension))
                .Select(extension => extension.TrimStart('.').ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(extension => extension);

        foreach (string fileType in fileTypes)
        {
            fileTypeComboBox.Items.Add(fileType);
        }

        fileTypeComboBox.SelectedIndex = 0;

        ApplyFilters();
    }

    /// <summary>
    /// Applies the filename and file-type filters to the available documents.
    /// </summary>
    private void ApplyFilters()
    {
        string searchText = searchTextBox.Text.Trim();

        string selectedFileType =
            fileTypeComboBox.SelectedItem?.ToString() ??
            UiMessages.AllDocumentTypes;

        IEnumerable<ListDocumentResult> filteredDocuments =
            _documents.Where(document =>
                !_workspaceDocumentIds.Contains(document.Id));

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            filteredDocuments = filteredDocuments.Where(document =>
                document.FileName.Contains(
                    searchText,
                    StringComparison.OrdinalIgnoreCase));
        }

        if (!string.Equals(
                selectedFileType,
                UiMessages.AllDocumentTypes,
                StringComparison.OrdinalIgnoreCase))
        {
            filteredDocuments = filteredDocuments.Where(document =>
                string.Equals(
                    Path.GetExtension(document.FileName).TrimStart('.'),
                    selectedFileType,
                    StringComparison.OrdinalIgnoreCase));
        }

        documentListView.Items.Clear();

        foreach (ListDocumentResult document in
                 filteredDocuments.OrderBy(
                     document => document.FileName))
        {
            ListViewItem item =
                new(document.FileName);

            item.SubItems.Add(
                Path.GetExtension(document.FileName)
                    .TrimStart('.')
                    .ToUpperInvariant());

            item.SubItems.Add(
                DocumentProcessingPresentationMapper.MapProcessingState(document.ProcessingState));

            item.Tag = document.Id;

            documentListView.Items.Add(item);
        }

        emptyStateLabel.Visible =
            documentListView.Items.Count == 0;

        UpdateColumnWidths();
    }

    /// <summary>
    /// Adjusts the document-list columns to fit the available client width.
    /// </summary>
    private void UpdateColumnWidths()
    {
        if (documentListView.Columns.Count < 3)
        {
            return;
        }

        int availableWidth =
            documentListView.ClientSize.Width;

        if (availableWidth <= 0)
        {
            return;
        }

        fileNameColumnHeader.Width =
            (int)(availableWidth * 0.70);

        typeColumnHeader.Width =
            (int)(availableWidth * 0.12);

        processingColumnHeader.Width =
            availableWidth -
            fileNameColumnHeader.Width -
            typeColumnHeader.Width;
    }

    /// <summary>
    /// Recalculates document-list column widths after a resize.
    /// </summary>
    private void OnDocumentListViewResize(
        object? sender,
        EventArgs e)
    {
        UpdateColumnWidths();
    }

    /// <summary>
    /// Reapplies the document filters after the search text changes.
    /// </summary>
    private void OnSearchTextChanged(
        object? sender,
        EventArgs e)
    {
        ApplyFilters();
    }

    /// <summary>
    /// Reapplies the document filters after the selected file type changes.
    /// </summary>
    private void OnFilterChanged(
        object? sender,
        EventArgs e)
    {
        ApplyFilters();
    }

    /// <summary>
    /// Validates and captures the checked document identifiers.
    /// </summary>
    private void OnAddButtonClick(
        object? sender,
        EventArgs e)
    {
        Guid[] selectedDocumentIds =
            [.. documentListView.CheckedItems
                .Cast<ListViewItem>()
                .Select(item => item.Tag)
                .OfType<Guid>()
                .Distinct()];

        if (selectedDocumentIds.Length == 0)
        {
            validationLabel.Text =
                UiMessages.SelectDocumentValidationMessage;

            return;
        }

        validationLabel.Text = string.Empty;
        SelectedDocumentIds = selectedDocumentIds;
        DialogResult = DialogResult.OK;
    }

    /// <summary>
    /// Inherits the base form display behavior.
    /// </summary>
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        UpdateColumnWidths();
        searchTextBox.Focus();
    }
}
