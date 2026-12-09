using System;
using System.Windows;
using Lazeyka.Core;

namespace Lazeyka.UI;

public partial class LogWindow : Window
{
    public LogWindow()
    {
        InitializeComponent();
        Theme.Attach(this);
        Box.Text = Log.RecentText();
        Box.ScrollToEnd();
        Log.LineAdded += OnLine;
        Closed += (_, _) => Log.LineAdded -= OnLine;
    }

    private void OnLine(string line) => Dispatcher.BeginInvoke(() =>
    {
        Box.AppendText(Environment.NewLine + line);
        if (Box.LineCount > 3000) Box.Text = Log.RecentText();
        Box.ScrollToEnd();
    });

    private void Folder_Click(object sender, RoutedEventArgs e) => Shell.Open(Paths.LogDir);
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
