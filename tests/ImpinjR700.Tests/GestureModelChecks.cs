using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using ImpinjR700;

internal static class GestureModelChecks
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        VerifyJointMotion();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                VerifyPreview();
                VerifyOfflineExperiment();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Require(thread.Join(TimeSpan.FromSeconds(15)), "验证手势界面超时。");
        if (failure != null)
        {
            throw new InvalidOperationException("手势界面验证失败。", failure);
        }
    }

    private static void VerifyJointMotion()
    {
        var now = TimeSpan.Zero;
        var half = HandMotion.Duration / 2;
        var motion = new HandMotion();
        motion.SetTarget(1, now);
        Require(!motion.IsMoving(now), "首次预测应直接显示目标状态。");
        var baseline = Angles(motion, now);
        motion.SetTarget(2, now);
        Require(Angles(motion, now).SequenceEqual(baseline), "过渡应从当前姿态开始。");
        Require(ChangedFingers(baseline, Angles(motion, half)).SequenceEqual(new[] { 2 }), "1 到 2 只能改变中指。");
        motion.SetTarget(2, half);
        Require(!motion.IsMoving(HandMotion.Duration), "重复的目标编号不得延长动画。");

        now = HandMotion.Duration;
        baseline = Angles(motion, now);
        motion.SetTarget(5, now);
        var current = Angles(motion, now + half);
        Require(ChangedFingers(baseline, current).SequenceEqual(new[] { 0, 3, 4 }), "2 到 5 只能改变拇指、无名指和小指。");
        motion.SetTarget(3, now + half);
        Require(Angles(motion, now + half).SequenceEqual(current), "预测中途改变时应从当前关节角度继续。");
        var final = Angles(motion, now + half + HandMotion.Duration);
        for (var finger = 0; finger < final.Length; finger++)
        {
            Require(final[finger] == HandSkeleton.Pose(finger is 1 or 2 or 3 ? 5 : 0, finger),
                "3 号应伸直食指、中指、无名指，收拢拇指和小指。");
        }

        var model = GloveMesh.Reference;
        var joints = new Matrix4x4[HandSkeleton.JointCount];
        for (var from = 0; from < GestureExperimentPlan.GestureCount; from++)
        {
            for (var to = 0; to < GestureExperimentPlan.GestureCount; to++)
            {
                motion.Clear();
                motion.SetTarget(from, TimeSpan.Zero);
                motion.SetTarget(to, TimeSpan.Zero);
                for (var finger = 0; finger < HandSkeleton.FingerCount; finger++)
                {
                    var start = HandSkeleton.Pose(from, finger);
                    var destination = HandSkeleton.Pose(to, finger);
                    var middle = motion.GetAngles(finger, half);
                    model.PlaceFinger(finger, middle, joints);
                    Require(start != destination || middle == start, "相同角度的关节应完全保持。");
                    Require(motion.GetAngles(finger, HandMotion.Duration) == destination, "应到达正确的关节角度。");
                    for (var segment = 1; segment < joints.Length; segment++)
                    {
                        var expected = model.Nodes[model.Fingers[finger][segment]].Offset.Length();
                        var length = Vector3.Distance(joints[segment - 1].Translation, joints[segment].Translation);
                        Require(MathF.Abs(length - expected) < .0001f,
                            "过渡期间各节指骨长度应保持不变。");
                    }
                }
            }
        }
    }

    private static HandSkeleton.JointAngles[] Angles(HandMotion motion, TimeSpan time) =>
        Enumerable.Range(0, HandSkeleton.FingerCount).Select(finger => motion.GetAngles(finger, time)).ToArray();

    private static int[] ChangedFingers(HandSkeleton.JointAngles[] start, HandSkeleton.JointAngles[] end) =>
        Enumerable.Range(0, start.Length).Where(finger => start[finger] != end[finger]).ToArray();

    private static void VerifyPreview()
    {
        using var preview = new GesturePreviewForm();
        _ = preview.Handle;
        var table = (TableLayoutPanel)preview.Controls[0];
        var label = (Label)table.GetControlFromPosition(0, 2)!;
        var diagram = (GestureDiagramControl)table.GetControlFromPosition(0, 1)!;
        Require(label.Text.Contains("伸直食指、中指和无名指，收拢拇指和小指"), "预览应优先展示 3 号及其正确指法。");
        SavePreview(preview, "分节骨骼手势3.png");

        var flow = table.GetControlFromPosition(0, 0)!;
        var demo = flow.Controls.Cast<Control>().Single(control => control.Text == "模拟预测 1 → 2 → 5");
        Click(demo);
        Require(label.Text.StartsWith("手势 1 "), "模拟预测按钮应发送第一帧预测编号。");
        var timer = Field<System.Windows.Forms.Timer>(preview, "_demoTimer");
        FireTick(timer);
        Require(label.Text.StartsWith("手势 2 "), "模拟预测应继续发送 2 号。");
        FireTick(timer);
        Require(label.Text.StartsWith("手势 5 ") && !timer.Enabled, "模拟预测应在 5 号结束。");

        var rendered = new System.Collections.Generic.HashSet<int>();
        for (var gesture = 0; gesture < GestureExperimentPlan.GestureCount; gesture++)
        {
            diagram.ClearPose();
            Click(flow.Controls[gesture]);
            Require(label.Text.StartsWith($"手势 {gesture} "), "编号按钮应按预测编号更新预览。");
            using var bitmap = new Bitmap(diagram.Width, diagram.Height);
            diagram.DrawToBitmap(bitmap, diagram.ClientRectangle);
            var imageDirectory = Environment.GetEnvironmentVariable("RFID_GESTURE_CHECK_IMAGES");
            if (!string.IsNullOrEmpty(imageDirectory))
            {
                bitmap.Save(Path.Combine(imageDirectory, $"手套模型-{gesture}.png"), ImageFormat.Png);
            }
            var hash = new HashCode();
            for (var y = 0; y < bitmap.Height; y += 8)
            {
                for (var x = 0; x < bitmap.Width; x += 8)
                {
                    hash.Add(bitmap.GetPixel(x, y));
                }
            }
            Require(rendered.Add(hash.ToHashCode()), "六种手势应各自绘制出独立姿态。");
        }
        SavePreview(preview, "分节骨骼手势5.png");
    }

    private static void VerifyOfflineExperiment()
    {
        using var main = new Form1(Path.Combine(Path.GetTempPath(), $"rfid-gesture-check-{Guid.NewGuid():N}.json"));
        _ = main.Handle;
        Click(Field<Button>(main, "buttonTestSignal"));
        Click(Field<Button>(main, "_buttonGestureExperiment"));
        using var form = Field<GestureExperimentForm>(main, "_gestureExperimentForm");
        var output = Path.Combine(Path.GetTempPath(), $"rfid-simulation-{Guid.NewGuid():N}");
        Field<TextBox>(form, "_outputDirectoryBox").Text = output;
        Click(Field<Button>(form, "_startButton"));
        var session = Field<GestureExperimentSession>(form, "_session");
        Require(session.Phase == GestureExperimentPhase.Countdown && session.Tags.Count == 0 &&
            Field<Label>(form, "_phaseLabel").Text.StartsWith("模拟"), "断开设备后应能从正常入口启动模拟实验。");

        var currentGesture = session.CurrentGesture;
        Click(Field<Button>(main, "buttonTestSignal"));
        var now = DateTime.Now.AddSeconds(1);
        var update = typeof(GestureExperimentForm).GetMethod("UpdatePresentation", PrivateInstance)!;
        void Show(TimeSpan elapsed)
        {
            now += elapsed;
            session.Advance(now);
            update.Invoke(form, new object[] { now });
        }

        Show(GestureExperimentPlan.CountdownDuration);
        Require(session.Phase == GestureExperimentPhase.Recording &&
            Field<Label>(form, "_phaseLabel").Text.Contains("展示手势"), "缺少信号时也应展示手势。");
        foreach (var label in new[] { Field<Label>(form, "_instructionLabel"), Field<Label>(form, "_remainingLabel") })
        {
            Require(label.Height >= TextRenderer.MeasureText(label.Text, label.Font).Height, "提示和计时文字应完整显示。");
        }
        SavePreview(form, "离线模拟手势实验.png");
        Show(GestureExperimentPlan.RecordingDuration);
        var diagram = Field<GestureDiagramControl>(form, "_gestureDiagram");
        var motion = Field<HandMotion>(diagram, "_motion");
        Require(session.Phase == GestureExperimentPhase.Resting && motion.Target == currentGesture, "休息时应保持上一个姿态。");
        Show(GestureExperimentPlan.RestDuration);
        Require(session.Phase == GestureExperimentPhase.Countdown && motion.Target == session.CurrentGesture,
            "休息结束应切换到下一试次的目标姿态。");
        Click(Field<Button>(form, "_endButton"));
        Require(Field<Button>(form, "_startButton").Enabled &&
            Field<Label>(form, "_phaseLabel").Text == "模拟实验已结束", "手动结束离线模拟后应可再次开始。");
        Require(!Directory.Exists(output), "离线模拟不得生成正式采集文件。");
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, PrivateInstance)!.GetValue(owner)!;

    private static void Click(Control control) =>
        typeof(Control).GetMethod("OnClick", PrivateInstance)!.Invoke(control, new object[] { EventArgs.Empty });

    private static void FireTick(System.Windows.Forms.Timer timer) =>
        typeof(System.Windows.Forms.Timer).GetMethod("OnTick", PrivateInstance)!.Invoke(timer, new object[] { EventArgs.Empty });

    private static void SavePreview(Form form, string name)
    {
        var directory = Environment.GetEnvironmentVariable("RFID_GESTURE_CHECK_IMAGES");
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        var screen = SystemInformation.VirtualScreen;
        var visible = form.Visible;
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(screen.Left - form.Width - 16, screen.Top);
        form.ShowInTaskbar = false;
        form.Show();
        try
        {
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(directory, name), ImageFormat.Png);
        }
        finally
        {
            if (!visible)
            {
                form.Hide();
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
