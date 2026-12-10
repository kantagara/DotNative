using System.Windows.Input;

namespace FniSlice.Avalonia.ViewModels;

/// <summary>A parameterless ICommand. CanExecute is re-checked when RaiseCanExecuteChanged is called.</summary>
public sealed class Command(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => execute();

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
