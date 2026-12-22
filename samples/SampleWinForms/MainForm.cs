namespace SampleWinForms;

internal sealed partial class MainForm : Form
{
    private Button _testButton = null!;
    private Label _resultLabel = null!;
    private int _clicks;

    public MainForm()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        _testButton = new Button
        {
            Name = "testButton",
            Text = "Run self-test",
            Location = new Point(20, 20),
            Size = new Size(150, 34)
        };
        _resultLabel = new Label
        {
            Name = "resultLabel",
            Text = "not-run",
            AutoSize = true,
            Location = new Point(20, 70)
        };

        _testButton.Click += TestButton_Click;
        Controls.Add(_testButton);
        Controls.Add(_resultLabel);

        Text = "SampleWinForms";
        ClientSize = new Size(340, 130);
    }

    private void TestButton_Click(object? sender, EventArgs e)
    {
        _clicks++;
        _resultLabel.Text = "clicks=" + _clicks;
    }

    public bool RunSelfTest()
    {
        bool initial = _resultLabel.Text == "not-run" && _testButton.Text == "Run self-test";
        TestButton_Click(this, EventArgs.Empty);
        bool clicked = _resultLabel.Text == "clicks=1" && _clicks == 1;
        _testButton.Text = "Renamed control still works";
        return initial && clicked && _testButton.Text == "Renamed control still works";
    }
}
