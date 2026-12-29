using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace WpfInfrastructure;
public class ViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
        CommandManager.InvalidateRequerySuggested();
        return true;
    }

    private string status = "Loading document…", title = "WPF document workspace";
    private bool ready, busy, dirty;
    public string Status { get => status; set => Set(ref status, value); }
    public string Title { get => title; set => Set(ref title, value); }
    public bool Ready { get => ready; set => Set(ref ready, value); }
    public bool Busy { get => busy; set => Set(ref busy, value); }
    public bool Dirty { get => dirty; set => Set(ref dirty, value); }
    public Dictionary<string, ICommand> Commands { get; } = [];
    public ObservableCollection<OutputItem> Outputs { get; } = [];

    private OutputItem? selectedOutput;
    public OutputItem? SelectedOutput { get => selectedOutput; set => Set(ref selectedOutput, value); }
}

public sealed record OutputItem(string Name, string Path, string Status);
public sealed class RelayCommand(Func<Task> execute, Func<bool> canExecute) : ICommand
{
    public bool CanExecute(object? parameter) => canExecute();
    public async void Execute(object? parameter) => await execute();
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
}
