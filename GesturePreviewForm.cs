namespace ImpinjR700;

/// <summary>查看手势预测结果。模拟输入与实际预测使用同一个更新入口。</summary>
public sealed class GesturePreviewForm : Form
{
    private static readonly int[] Demo = [1, 2, 5];
    private readonly GestureDiagramControl _diagram = new() { Dock = DockStyle.Fill };
    private readonly Label _description = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Button[] _poseButtons = new Button[GestureExperimentPlan.GestureCount];
    private readonly System.Windows.Forms.Timer _demoTimer = new() { Interval = 950 };
    private int _demoIndex;

    public GesturePreviewForm()
    {
        Text = "手势骨骼预览";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(650, 510);
        MinimumSize = new Size(490, 380);
        Font = new Font("Microsoft YaHei", 10);
        BackColor = _diagram.BackColor;

        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        var controls = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        for (var gesture = 0; gesture < _poseButtons.Length; gesture++)
        {
            var prediction = gesture;
            var button = new Button { Text = gesture.ToString(), AccessibleName = $"输入预测手势 {gesture}", Width = 44 };
            button.Click += (_, _) => PresentPrediction(prediction);
            _poseButtons[gesture] = button;
            controls.Controls.Add(button);
        }
        var demoButton = new Button { Text = "模拟预测 1 → 2 → 5", AutoSize = true };
        demoButton.Click += (_, _) =>
        {
            _demoTimer.Stop();
            _demoIndex = 0;
            ShowPrediction(Demo[_demoIndex]);
            _demoTimer.Start();
        };
        controls.Controls.Add(demoButton);
        content.Controls.Add(controls, 0, 0);
        content.Controls.Add(_diagram, 0, 1);
        content.Controls.Add(_description, 0, 2);
        Controls.Add(content);

        _demoTimer.Tick += (_, _) =>
        {
            ShowPrediction(Demo[++_demoIndex]);
            if (_demoIndex == Demo.Length - 1)
            {
                _demoTimer.Stop();
            }
        };
        PresentPrediction(3);
    }

    /// <summary>在界面线程传入分类器输出的手势编号。接受 0～5。</summary>
    public void PresentPrediction(int gesture)
    {
        _demoTimer.Stop();
        ShowPrediction(gesture);
    }

    private void ShowPrediction(int gesture)
    {
        _diagram.PresentPrediction(gesture);
        _description.Text = $"手势 {gesture}  ·  {HandSkeleton.Descriptions[gesture]}";
        for (var index = 0; index < _poseButtons.Length; index++)
        {
            _poseButtons[index].BackColor = index == gesture ? Color.FromArgb(206, 225, 234) : SystemColors.Control;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _demoTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
