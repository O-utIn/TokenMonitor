using System.Windows;
using TokenMonitor.Services;

namespace TokenMonitor;

public partial class DeepSeekKeyDialog : Window
{
    public string ApiKey => KeyBox.Password;

    public DeepSeekKeyDialog(string currentKey)
    {
        InitializeComponent();
        KeyBox.Password = currentKey;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DarkTitleBar.Apply(this);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
