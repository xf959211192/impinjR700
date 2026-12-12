using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace ImpinjR700;

/// <summary>接收预测的手势编号，并用同一套关节链实时绘制。</summary>
public sealed class GestureDiagramControl : Control
{
    private const int FrameWidth = 520;
    private const int FrameHeight = 350;
    private GloveRenderer? _renderer;
    private readonly HandMotion _motion = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };

    public GestureDiagramControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(245, 249, 252);
        ForeColor = Color.FromArgb(70, 87, 100);
        AccessibleName = "手势骨骼模型";
        _timer.Tick += (_, _) =>
        {
            if (!_motion.IsMoving(_clock.Elapsed))
            {
                _timer.Stop();
            }
            Invalidate();
        };
    }

    /// <summary>在界面线程传入 0～5 的手势预测结果。</summary>
    public void PresentPrediction(int gesture) => ShowGesture(gesture);

    internal void ShowGesture(int gesture)
    {
        if (_motion.Target == gesture)
        {
            return;
        }
        var now = _clock.Elapsed;
        _motion.SetTarget(gesture, now);
        if (_motion.IsMoving(now))
        {
            _timer.Start();
        }
        Invalidate();
    }

    internal void ClearPose()
    {
        _motion.Clear();
        _timer.Stop();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var scale = Math.Min(ClientSize.Width / (float)FrameWidth, ClientSize.Height / (float)FrameHeight);
        if (scale <= 0)
        {
            return;
        }

        var graphics = e.Graphics;
        var state = graphics.Save();
        graphics.TranslateTransform((ClientSize.Width - FrameWidth * scale) / 2,
            (ClientSize.Height - FrameHeight * scale) / 2);
        graphics.ScaleTransform(scale, scale);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        DrawBackboard(graphics);
        if (_motion.Target.HasValue)
        {
            (_renderer ??= new GloveRenderer()).Draw(graphics, _motion, _clock.Elapsed);
        }
        else
        {
            using var brush = new SolidBrush(ForeColor);
            using var font = new Font(Font.FontFamily, 22, FontStyle.Regular, GraphicsUnit.Pixel);
            using var layout = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            graphics.DrawString("手势示意", font, brush, new RectangleF(0, 0, FrameWidth, FrameHeight), layout);
        }
        graphics.Restore(state);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _renderer?.Dispose();
        }
        base.Dispose(disposing);
    }

    private static void DrawBackboard(Graphics graphics)
    {
        var bounds = new Rectangle(10, 8, 500, 334);
        using var plate = new GraphicsPath();
        const int corner = 22;
        plate.AddArc(bounds.Left, bounds.Top, corner, corner, 180, 90);
        plate.AddArc(bounds.Right - corner, bounds.Top, corner, corner, 270, 90);
        plate.AddArc(bounds.Right - corner, bounds.Bottom - corner, corner, corner, 0, 90);
        plate.AddArc(bounds.Left, bounds.Bottom - corner, corner, corner, 90, 90);
        plate.CloseFigure();
        using var fill = new LinearGradientBrush(bounds, Color.FromArgb(242, 245, 246),
            Color.FromArgb(216, 225, 230), LinearGradientMode.Vertical);
        graphics.FillPath(fill, plate);
        using var edge = new Pen(Color.FromArgb(192, 204, 212), 1);
        graphics.DrawPath(edge, plate);
    }
}
