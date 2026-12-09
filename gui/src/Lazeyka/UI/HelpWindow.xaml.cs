using System.Windows;

namespace Lazeyka.UI;

public partial class HelpWindow : Window
{
    public HelpWindow()
    {
        InitializeComponent();
        Theme.Attach(this);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
