namespace ImpinjR700;

internal static class HandSkeleton
{
    internal const int FingerCount = 5;
    internal const int JointCount = 3;

    // 拇指到小指，角度参考 RFID_Gesture_Hand_Palm.html，3 号使用论文指法。
    private static readonly (JointAngles Extended, JointAngles Curled)[] Fingers =
    [
        (new(-49, 0, 0, 0), new(-4, 29, 43, 48, 9)),
        (new(-5, 0, 0, 0), CurledFinger(-5)),
        (new(-1, 0, 0, 0), CurledFinger(-1)),
        (new(4, 0, 0, 0), CurledFinger(4)),
        (new(12, 0, 0, 0), CurledFinger(12))
    ];

    internal static readonly string[] Descriptions =
    [
        "五指收拢，握拳",
        "伸直食指，收拢其余四指",
        "伸直食指和中指，收拢其余三指",
        "伸直食指、中指和无名指，收拢拇指和小指",
        "伸直食指、中指、无名指和小指，收拢拇指",
        "五指伸直，张开手掌"
    ];

    internal static JointAngles Pose(int gesture, int finger) =>
        (finger == 0 ? gesture == 5 : gesture >= finger) ? Fingers[finger].Extended : Fingers[finger].Curled;

    private static JointAngles CurledFinger(float spread) => new(spread * .35f, 66, 88, 55);

    internal readonly record struct JointAngles(float Spread, float BaseFlex, float MiddleFlex, float TipFlex, float MiddleSpread = 0)
    {
        internal float FlexAt(int segment) => segment switch { 0 => BaseFlex, 1 => MiddleFlex, _ => TipFlex };
        internal float SplayAt(int segment) => segment switch { 0 => Spread, 1 => MiddleSpread, _ => 0 };

        internal static JointAngles Between(JointAngles start, JointAngles end, float progress) => new(
            Lerp(start.Spread, end.Spread, progress), Lerp(start.BaseFlex, end.BaseFlex, progress),
            Lerp(start.MiddleFlex, end.MiddleFlex, progress), Lerp(start.TipFlex, end.TipFlex, progress),
            Lerp(start.MiddleSpread, end.MiddleSpread, progress));

        private static float Lerp(float start, float end, float progress) => start + (end - start) * progress;
    }
}

internal sealed class HandMotion
{
    internal static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(360);
    private readonly HandSkeleton.JointAngles[] _startingAngles = new HandSkeleton.JointAngles[HandSkeleton.FingerCount];
    private TimeSpan _started;
    private bool _interpolate;

    internal int? Target { get; private set; }

    internal void SetTarget(int gesture, TimeSpan now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(gesture);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(gesture, GestureExperimentPlan.GestureCount);
        if (Target == gesture)
        {
            return;
        }
        var previous = Target;
        var changes = false;
        for (var finger = 0; finger < HandSkeleton.FingerCount; finger++)
        {
            _startingAngles[finger] = previous.HasValue ? GetAngles(finger, now) : HandSkeleton.Pose(gesture, finger);
            changes |= _startingAngles[finger] != HandSkeleton.Pose(gesture, finger);
        }
        Target = gesture;
        _started = now;
        _interpolate = changes;
    }

    internal void Clear()
    {
        Target = null;
        _interpolate = false;
    }

    internal bool IsMoving(TimeSpan now) => _interpolate && now - _started < Duration;

    internal HandSkeleton.JointAngles GetAngles(int finger, TimeSpan now)
    {
        var destination = HandSkeleton.Pose(Target ?? throw new InvalidOperationException("尚未设置手势。"), finger);
        if (!IsMoving(now))
        {
            return destination;
        }
        var linear = (float)Math.Clamp((now - _started) / Duration, 0, 1);
        return HandSkeleton.JointAngles.Between(_startingAngles[finger], destination, linear * linear * (3 - 2 * linear));
    }
}
