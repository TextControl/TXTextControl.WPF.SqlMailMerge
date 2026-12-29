using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using TXTextControl;
using WpfInfrastructure;

namespace WpfInvoiceGenerator;
public sealed class InvoiceViewModel : ViewModel
{
    public ObservableCollection<Invoice> Invoices { get; } = [];

    private Invoice? selectedInvoice;
    private int completed;
    private bool isTemplate;
    public Invoice? SelectedInvoice { get => selectedInvoice; set => Set(ref selectedInvoice, value); }
    public int Completed { get => completed; set => Set(ref completed, value); }
    public bool IsTemplate { get => isTemplate; set => Set(ref isTemplate, value); }
}

public partial class MainWindow : CampaignWindow
{
    private readonly InvoiceViewModel vm = new()
    {
        Title = "Invoice workspace · TX Text Control WPF"
    };
    private byte[] template = [];
    private CancellationTokenSource? batchCancellation;
    public MainWindow()
    {
        InitializeComponent();
        Configure(vm, "InvoiceGenerator");
        Register("Template", ShowTemplate);
        Register("Preview", PreviewSelected, () => vm.SelectedInvoice != null);
        Register("Batch", GenerateBatch, () => vm.Invoices.Count > 0);
        Register("ShowInvoices", ShowWorkflow);
        Register("SaveTemplate", SaveTemplate, () => vm.IsTemplate);
        vm.Commands["CancelBatch"] = new RelayCommand(() =>
        {
            batchCancellation?.Cancel();
            return Task.CompletedTask;
        }, () => batchCancellation != null);
        StartWorkflow();
    }

    protected override Task InitializeDocument()
    {
        string database = Path.Combine(OutputFolder, "wpf-invoices.db");
        InvoiceStore.Seed(database);
        string? connection = Environment.GetEnvironmentVariable("TX_WPF_SQLSERVER");
        foreach (var invoice in string.IsNullOrWhiteSpace(connection) ? InvoiceStore.ReadSqlite(database) : InvoiceStore.ReadSqlServer(connection))
            vm.Invoices.Add(invoice);
        vm.SelectedInvoice = vm.Invoices.FirstOrDefault();
        template = File.Exists(Asset("invoice-template.docx")) ? File.ReadAllBytes(Asset("invoice-template.docx")) : InvoiceDocuments.CreateTemplate();
        ShowTemplate();
        ShowWorkflow();
        return Task.CompletedTask;
    }

    private void ShowTemplate()
    {
        Editor.Load(template, BinaryStreamType.WordprocessingML, new LoadSettings { ApplicationFieldFormat = ApplicationFieldFormat.MSWord, LoadSubTextParts = true });
        State.Dirty = false;
        vm.IsTemplate = true;
        State.Status = "Template view · editable merge fields and repeating Items row";
        Editor.ScrollLocation = new System.Windows.Point(0, 0);
    }

    private void SaveTemplate()
    {
        byte[] candidate = Docx();
        InvoiceDocuments.ValidateTemplate(candidate);
        template = candidate;
        State.Dirty = false;
        State.Status = "Current document stored as the merge template";
    }

    protected override void OpenDocument()
    {
        if (!CanDiscard())
            return;
        string? file = ChooseInput("Word template (*.docx)|*.docx");
        if (file == null)
            return;
        using var candidate = new ServerTextControl();
        candidate.Create();
        candidate.Load(file, StreamType.WordprocessingML);
        template = File.ReadAllBytes(file);
        ShowTemplate();
    }

    private async Task PreviewSelected()
    {
        var invoice = vm.SelectedInvoice ?? throw new InvalidOperationException("Select an invoice.");
        byte[] source = template.ToArray();
        var result = await StaWorker.Run(() => InvoiceDocuments.Merge(source, invoice));
        LoadDocument(result.Docx);
        vm.IsTemplate = false;
        State.Status = $"{invoice.Number} · {invoice.Items.Count} items · total {invoice.Total:C2}";
        Editor.ScrollLocation = new System.Windows.Point(0, 0);
    }

    private async Task GenerateBatch()
    {
        byte[] source = template.ToArray();
        var records = vm.Invoices.ToArray();
        string directory = Path.Combine(OutputFolder, "Invoices-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(directory);
        vm.Completed = 0;
        var progress = new Progress<OutputItem>(item =>
        {
            vm.Outputs.Add(item);
            if (item.Path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                vm.Completed++;
        });
        using var cancel = batchCancellation = new CancellationTokenSource();
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        try
        {
            await StaWorker.Run(() =>
            {
                foreach (var invoice in records)
                {
                    cancel.Token.ThrowIfCancellationRequested();
                    var result = InvoiceDocuments.Merge(source, invoice);
                    string safe = string.Concat(invoice.Number.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));
                    foreach (var(extension, bytes)in new[]
                    {
                        ("docx", result.Docx),
                        ("pdf", result.Pdf)
                    }

                    )
                    {
                        string file = Path.Combine(directory, safe + "." + extension);
                        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
                        stream.Write(bytes);
                        ((IProgress<OutputItem>)progress).Report(new(Path.GetFileName(file), file, "Generated"));
                    }
                }

                return directory;
            });
        }
        finally
        {
            batchCancellation = null;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }

        await Dispatcher.InvokeAsync(() =>
        {
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        vm.Status = $"Generated {records.Length} DOCX files and {records.Length} PDFs";
        ShowWorkflow();
    }

    protected override void OnClosedWorkflow() => batchCancellation?.Cancel();
    protected override List<Snapshot> ScreenshotScenarios() => [Shot("01-invoice-template", () =>
    {
        ShowTemplate();
        ShowWorkflow();
    }), new("02-sql-invoice-selection", async () =>
    {
        vm.SelectedInvoice = vm.Invoices[1];
        await PreviewSelected();
        ShowWorkflow();
    }), new("03-merged-invoice", async () =>
    {
        vm.SelectedInvoice = vm.Invoices[^1];
        await PreviewSelected();
        ShowWorkflow();
        Editor.Zoom(85);
    }), new("04-batch-results", async () =>
    {
        await GenerateBatch();
    })];
    public override async Task RunChecks()
    {
        string database = Path.Combine(OutputFolder, "wpf-invoices.db");
        InvoiceStore.Seed(database);
        var records = InvoiceStore.ReadSqlite(database);
        Check(records.Count == 3 && records[0].Items.Count == 1 && records[^1].Items.Count == 4, "Idempotent master/detail seed");
        string before = Convert.ToHexString(SHA256.HashData(template));
        InvoiceDocuments.ValidateTemplate(template);
        bool missing = false;
        try
        {
            InvoiceDocuments.ValidateTemplate(DocumentFactory.Build("Missing fields", [DocumentFactory.P("No merge fields")]));
        }
        catch (InvalidDataException)
        {
            missing = true;
        }

        Check(missing, "Incomplete template rejected");
        vm.SelectedInvoice = records[0];
        Check(vm.Commands["Preview"].CanExecute(null), "Preview command enabled for selected invoice");
        await PreviewSelected();
        Check(Editor.Text.Contains(records[0].Customer) && Editor.Text.Contains(records[0].Total.ToString("C2", System.Globalization.CultureInfo.GetCultureInfo("en-US"))), "Invoice values and rounded total");
        Check(Editor.Tables.Count == 1, "Repeating invoice table");
        vm.SelectedInvoice = null;
        Check(!vm.Commands["Preview"].CanExecute(null), "Preview disabled without a selection");
        vm.SelectedInvoice = vm.Invoices[^1];
        await PreviewSelected();
        Check(Editor.Text.Contains("Document hosting"), "Repeated item rows");
        await GenerateBatch();
        Check(vm.Outputs.Count == 6 && vm.Completed == 3, "Bound output list and progress");
        foreach (var item in vm.Outputs)
        {
            Check(File.Exists(item.Path) && new FileInfo(item.Path).Length > 100, "Batch output exists");
            if (item.Path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                VerifyPdf(item.Path);
        }

        Check(before == Convert.ToHexString(SHA256.HashData(template)), "Preview and batch preserve template bytes");
        Directory.CreateDirectory(Path.GetDirectoryName(Asset("invoice-template.docx"))!);
        File.WriteAllBytes(Asset("invoice-template.docx"), template);
    }
}
