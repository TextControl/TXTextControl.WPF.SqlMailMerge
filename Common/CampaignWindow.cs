using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Ribbon;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TXTextControl;
using TxEditor = TXTextControl.WPF.TextControl;
using TxSidebar = TXTextControl.WPF.Sidebar;

namespace WpfInfrastructure;
public abstract class CampaignWindow : RibbonWindow
{
    protected TxEditor Editor => (TxEditor)FindName("DocumentEditor");
    protected TxSidebar Sidebar => (TxSidebar)FindName("NativeSidebar");
    protected TxSidebar WorkflowPanel => (TxSidebar)FindName("WorkflowSidebar");
    protected Ribbon Ribbon => (Ribbon)FindName("MainRibbon");
    protected RibbonTab WorkflowRibbon => (RibbonTab)FindName("WorkflowTab");
    protected ViewModel State { get; private set; } = null!;
    protected bool IsLoading { get; private set; }
    protected bool IsAutomated => Args.Contains("--self-test") || Args.Contains("--screenshots");
    protected string OutputFolder { get; private set; } = "";

    protected string? CurrentPath;
    protected Func<string, string, bool>? Confirmation;
    private string[] Args = [];
    private readonly BindingErrors bindingErrors = new();
    protected static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };
    protected void Configure(ViewModel state, string key)
    {
        State = state;
        Args = Environment.GetCommandLineArgs();
        string? Argument(string name)
        {
            int i = Array.IndexOf(Args, name);
            return i >= 0 && i + 1 < Args.Length ? Args[i + 1] : null;
        }

        OutputFolder = Path.GetFullPath(Argument("--work") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TextControlWpfSamples", key));
        Directory.CreateDirectory(OutputFolder);
        Register("Open", OpenDocument);
        Register("Save", SaveDocument);
        Register("SaveAs", SaveAs);
        Register("ExportPdf", ExportPdf);
        Register("Print", () => Editor.Print(State.Title, true));
        Register("Styles", () =>
        {
            Sidebar.ContentLayout = TxSidebar.SidebarContentLayout.Styles;
            Sidebar.IsShown = !Sidebar.IsShown;
        });
        Register("OpenOutput", () => Process.Start(new ProcessStartInfo(State.SelectedOutput!.Path) { UseShellExecute = true }), () => State.SelectedOutput != null);
        Closing += (_, e) =>
        {
            if (!IsAutomated && !CanDiscard())
                e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingErrors);
            OnClosedWorkflow();
        };
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
        Editor.Changed += (_, _) =>
        {
            if (!IsLoading)
            {
                State.Dirty = true;
                DocumentChanged();
            }
        };
    }

    protected void StartWorkflow()
    {
        DataContext = State;
        bool started = false;
        ContentRendered += async (_, _) =>
        {
            if (started)
                return;
            started = true;
            try
            {
                Editor.FormattingPrinter = "Standard";
                await InitializeDocument();
                Editor.Zoom(100);
                State.Ready = true;
                await RenderReady();
                var version = Editor.GetVersionInfo();
                File.WriteAllText(Path.Combine(OutputFolder, "runtime.json"), JsonSerializer.Serialize(new { assembly = typeof(TxEditor).Assembly.FullName, edition = version.Level.ToString(), runtime = Environment.Version.ToString(), bindings = bindingErrors.Messages }, JsonOptions));
                if (Args.Contains("--self-test"))
                {
                    await RunChecks();
                    await RenderReady();
                    Check(bindingErrors.Messages.Count == 0, "WPF binding diagnostics: " + string.Join("; ", bindingErrors.Messages));
                    File.WriteAllText(Path.Combine(OutputFolder, "test-result.txt"), "PASS");
                    Close();
                }
#if BLOG_SCREENSHOTS
                else if (Args.Contains("--screenshots"))
                {
                    int i = Array.IndexOf(Args, "--output");
                    if (i < 0 || i + 1 >= Args.Length) throw new ArgumentException("--output is required.");
                    var hwnd = new WindowInteropHelper(this).Handle;
                    BlogScreenshots.WindowLayout.SetSizeInPixels(hwnd, 2100, 1450);
                    await RenderReady();
                    var capture = new BlogScreenshots.CaptureSession(Args[i + 1]);
                    var scenarios = ScreenshotScenarios();
                    foreach (var scenario in scenarios)
                    {
                        await scenario.Prepare();
                        await RenderReady();
                        await capture.CaptureAsync(scenario.Window?.Invoke() ?? hwnd, scenario.Name);
                    }
                    Check(bindingErrors.Messages.Count == 0, "WPF binding errors while capturing.");
                    capture.Complete(4);
                    Close();
                }
#else
                else if (Args.Contains("--screenshots"))
                    throw new InvalidOperationException("Build with BlogScreenshotsRoot to enable the optional screenshot adapter.");
#endif
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(OutputFolder, "test-result.txt"), error.ToString());
                State.Status = error.Message;
                if (IsAutomated)
                {
                    Environment.ExitCode = 1;
                    Close();
                }
            }
        };
    }

    protected abstract Task InitializeDocument();
    public abstract Task RunChecks();
    protected virtual void DocumentChanged()
    {
    }

    protected virtual void OnClosedWorkflow()
    {
    }

    protected virtual List<Snapshot> ScreenshotScenarios() => [];
    protected sealed record Snapshot(string Name, Func<Task> Prepare, Func<nint>? Window = null);
    protected static Snapshot Shot(string name, Action prepare) => new(name, () =>
    {
        prepare();
        return Task.CompletedTask;
    });
    protected void Register(string name, Action action, Func<bool>? condition = null) => Register(name, () =>
    {
        action();
        return Task.CompletedTask;
    }, condition);
    protected void Register(string name, Func<Task> action, Func<bool>? condition = null)
    {
        State.Commands[name] = new RelayCommand(async () =>
        {
            State.Busy = true;
            try
            {
                await action();
            }
            catch (Exception error)
            {
                State.Status = "Could not complete the action: " + error.Message;
            }
            finally
            {
                State.Busy = false;
            }
        }, () => State.Ready && !State.Busy && (condition?.Invoke() ?? true));
    }

    protected void LoadDocument(byte[] bytes, BinaryStreamType type = BinaryStreamType.WordprocessingML)
    {
        IsLoading = true;
        try
        {
            Editor.Load(bytes, type);
            State.Dirty = false;
        }
        finally
        {
            IsLoading = false;
        }
    }

    protected bool CanDiscard() => !State.Dirty || Confirm("Discard unsaved document changes?", "Unsaved changes");
    protected bool Confirm(string message, string title) => Confirmation?.Invoke(message, title) ?? (IsAutomated || MessageBox.Show(this, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);
    protected string? ChooseOutput(string name, string filter)
    {
        var dialog = new SaveFileDialog
        {
            FileName = name,
            Filter = filter,
            InitialDirectory = OutputFolder,
            OverwritePrompt = true
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    protected string? ChooseInput(string filter)
    {
        var dialog = new OpenFileDialog
        {
            Filter = filter,
            CheckFileExists = true
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    protected virtual void OpenDocument()
    {
        if (!CanDiscard())
            return;
        var path = ChooseInput(DocumentFilter);
        if (path != null)
            OpenFile(path);
    }

    protected const string DocumentFilter = "Word document (*.docx)|*.docx|Rich text (*.rtf)|*.rtf|HTML (*.html)|*.html|TX document (*.tx)|*.tx";
    protected static StreamType Format(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".docx" => StreamType.WordprocessingML,
        ".rtf" => StreamType.RichTextFormat,
        ".html" or ".htm" => StreamType.HTMLFormat,
        ".tx" => StreamType.InternalUnicodeFormat,
        _ => throw new NotSupportedException("Choose DOCX, RTF, HTML or TX.")};
    protected void OpenFile(string path)
    {
        using var candidate = new ServerTextControl();
        candidate.Create();
        candidate.Load(path, Format(path));
        candidate.Save(out byte[] native, BinaryStreamType.InternalUnicodeFormat);
        LoadDocument(native, BinaryStreamType.InternalUnicodeFormat);
        CurrentPath = path;
        State.Status = "Opened " + Path.GetFileName(path);
    }

    protected virtual void SaveDocument()
    {
        if (CurrentPath == null)
            SaveAs();
        else
            SaveTo(CurrentPath);
    }

    protected void SaveAs()
    {
        var path = ChooseOutput("document.docx", DocumentFilter);
        if (path != null)
            SaveTo(path);
    }

    protected void SaveTo(string path)
    {
        Editor.Save(path, Format(path));
        CurrentPath = path;
        State.Dirty = false;
        State.Status = "Saved " + Path.GetFileName(path);
    }

    protected virtual void ExportPdf()
    {
        var path = ChooseOutput("document.pdf", "PDF (*.pdf)|*.pdf");
        if (path != null)
        {
            Editor.Save(path, StreamType.AdobePDF);
            AddOutput(path, "Exported");
        }
    }

    protected void AddOutput(string path, string status)
    {
        State.SelectedOutput = new(Path.GetFileName(path), path, status);
        State.Outputs.Add(State.SelectedOutput);
        State.Status = status + " · " + Path.GetFileName(path);
    }

    protected void ShowWorkflow()
    {
        Sidebar.IsShown = false;
        WorkflowPanel.IsShown = true;
        Ribbon.SelectedItem = WorkflowRibbon;
    }

    protected void Go(string text, bool select = true)
    {
        int start = Editor.Find(text, 0, FindOptions.MatchCase | FindOptions.NoMessageBox);
        Check(start >= 0, "Missing text: " + text);
        Editor.Select(start, select ? text.Length : 0);
        Editor.InputPosition.ScrollTo(InputPosition.ScrollPosition.Top);
        Editor.Focus();
        Editor.ScrollLocation = new System.Windows.Point(Editor.ScrollLocation.X, Math.Max(0, Editor.ScrollLocation.Y - 1200));
    }

    protected static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    protected static void VerifyPdf(string path) => Check(File.ReadAllBytes(path).Take(5).SequenceEqual("%PDF-"u8.ToArray()), "PDF signature: " + Path.GetFileName(path));
    protected byte[] Docx()
    {
        Editor.Save(out byte[] bytes, BinaryStreamType.WordprocessingML);
        return bytes;
    }

    protected static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", name);
    protected async Task RenderReady()
    {
        await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int frames = 0;
        EventHandler handler = (_, _) =>
        {
            if (++frames >= 2)
                completion.TrySetResult();
        };
        CompositionTarget.Rendering += handler;
        try
        {
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            CompositionTarget.Rendering -= handler;
        }
    }

    private sealed class BindingErrors : TraceListener
    {
        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
                Messages.Add(message);
        }
    }
}
