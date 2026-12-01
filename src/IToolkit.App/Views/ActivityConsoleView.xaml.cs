namespace IToolkit.App.Views;

using System.Windows.Controls;
using IToolkit.App.ViewModels;

public partial class ActivityConsoleView : UserControl
{
    private bool _scrollPending;

    public ActivityConsoleView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ActivityConsoleViewModel oldVm)
        {
            oldVm.LogEntryAppended -= OnLogEntryAppended;
        }

        if (e.NewValue is ActivityConsoleViewModel newVm)
        {
            newVm.LogEntryAppended += OnLogEntryAppended;
        }
    }

    private void OnLogEntryAppended()
    {
        if (_scrollPending || DataContext is not ActivityConsoleViewModel vm || !vm.AutoScroll || LogListBox.Items.Count == 0)
        {
            return;
        }

        _scrollPending = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            _scrollPending = false;
            if (DataContext is ActivityConsoleViewModel activeVm && activeVm.AutoScroll && LogListBox.Items.Count > 0)
            {
                try
                {
                    LogListBox.ScrollIntoView(LogListBox.Items[^1]);
                }
                catch
                {
                    // Ignore transient layout or glyph errors during auto-scroll
                }
            }
        });
    }
}
