using System.Windows;
using System.Windows.Controls.Primitives;

namespace SampleWpf;

public partial class TestWindow : Window
{
    public TestWindow()
    {
        InitializeComponent();
    }

    private void TestButton_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "clicked";
    }

    public bool RunSelfTest()
    {
        bool initial = StatusText.Text == "not-run" && Equals(TestButton.Content, "Run self-test");
        TestButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return initial && StatusText.Text == "clicked";
    }
}
