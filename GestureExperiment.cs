using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ImpinjR700
{
    /// <summary>
    /// 手势实验的固定参数与可复现的随机试次顺序生成器。
    /// </summary>
    public static class GestureExperimentPlan
    {
        public const int GestureCount = 6;
        public const int TrialsPerGesture = 30;
        public const int TotalTrialCount = GestureCount * TrialsPerGesture;
        public static readonly TimeSpan CountdownDuration = TimeSpan.FromSeconds(3);
        public static readonly TimeSpan RecordingDuration = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan ValidWindowStart = TimeSpan.FromSeconds(1);
        public static readonly TimeSpan ValidWindowEnd = TimeSpan.FromSeconds(4);
        public static readonly TimeSpan RestDuration = TimeSpan.FromSeconds(3);

        public static IReadOnlyList<GestureTrialDefinition> Create(Random? random = null)
        {
            random ??= new Random();
            var remaining = Enumerable.Repeat(TrialsPerGesture, GestureCount).ToArray();
            var gestures = new List<int>(TotalTrialCount);

            if (!BuildSequence(remaining, gestures, random))
            {
                throw new InvalidOperationException("无法生成符合连续手势限制的实验顺序。");
            }

            return gestures
                .Select((gesture, index) => new GestureTrialDefinition(index + 1, gesture))
                .ToArray();
        }

        private static bool BuildSequence(int[] remaining, List<int> gestures, Random random)
        {
            if (gestures.Count == TotalTrialCount)
            {
                return true;
            }

            var candidates = Enumerable.Range(0, GestureCount)
                .Where(gesture => remaining[gesture] > 0 && !WouldExceedRepeatLimit(gestures, gesture))
                .OrderBy(_ => random.Next())
                .ToArray();

            foreach (var gesture in candidates)
            {
                remaining[gesture]--;
                gestures.Add(gesture);

                if (BuildSequence(remaining, gestures, random))
                {
                    return true;
                }

                gestures.RemoveAt(gestures.Count - 1);
                remaining[gesture]++;
            }

            return false;
        }

        private static bool WouldExceedRepeatLimit(IReadOnlyList<int> gestures, int nextGesture)
        {
            return gestures.Count >= 2 &&
                   gestures[^1] == nextGesture &&
                   gestures[^2] == nextGesture;
        }

        public static bool IsInValidWindow(TimeSpan relativeTime)
        {
            return relativeTime >= ValidWindowStart && relativeTime <= ValidWindowEnd;
        }
    }

    public readonly record struct GestureTrialDefinition(int TrialId, int Gesture);

    public readonly record struct ExperimentTagDefinition(string Channel, string Epc, bool IsBlankEpc = false);

    public readonly record struct LiveTagStatus(
        string Epc,
        string Antenna,
        double Rssi,
        int ReadCount,
        DateTime LastSeen);

    public enum GestureExperimentPhase
    {
        WaitingForTags,
        Countdown,
        Recording,
        Resting,
        Paused,
        Completed,
        Ended
    }

    public sealed class GestureExperimentSession
    {
        private readonly object _sync = new();
        private readonly IReadOnlyDictionary<string, string> _channelByEpc;
        private readonly string? _blankEpcChannel;
        private readonly List<TrialRun> _plannedRuns;
        private readonly List<TrialRun> _allRuns;
        private readonly Queue<TrialRun> _retryRuns = new();
        private readonly List<ExperimentRawRead> _rawReads = new();
        private readonly Func<string, string> _resolveEpc;
        private int _nextPlannedIndex;
        private TrialRun? _currentRun;
        private DateTime _phaseStartedAt;
        private DateTime _pausedAt;
        private GestureExperimentPhase _phase = GestureExperimentPhase.WaitingForTags;

        public GestureExperimentSession(
            string subjectId,
            string sessionId,
            IReadOnlyList<ExperimentTagDefinition> tags,
            IReadOnlyList<GestureTrialDefinition> plan,
            Func<string, string>? resolveEpc = null)
        {
            SubjectId = ValidateIdentifier(subjectId, "受试者编号");
            SessionId = ValidateIdentifier(sessionId, "实验编号");
            Tags = ValidateTags(tags);
            _resolveEpc = resolveEpc ?? (epc => epc);
            Plan = plan?.ToArray() ?? throw new ArgumentNullException(nameof(plan));
            if (Plan.Count != GestureExperimentPlan.TotalTrialCount)
            {
                throw new ArgumentException($"实验计划必须包含 {GestureExperimentPlan.TotalTrialCount} 个试次。", nameof(plan));
            }

            _channelByEpc = Tags
                .Where(item => !item.IsBlankEpc)
                .ToDictionary(item => item.Epc, item => item.Channel, StringComparer.Ordinal);
            _blankEpcChannel = Tags
                .Where(item => item.IsBlankEpc)
                .Select(item => item.Channel)
                .SingleOrDefault();
            _plannedRuns = Plan.Select(item => new TrialRun(item.TrialId, item.Gesture, 1)).ToList();
            _allRuns = _plannedRuns.ToList();
        }

        public string SubjectId { get; }
        public string SessionId { get; }
        public IReadOnlyList<ExperimentTagDefinition> Tags { get; }
        public IReadOnlyList<GestureTrialDefinition> Plan { get; }

        public GestureExperimentPhase Phase
        {
            get { lock (_sync) return _phase; }
        }

        public int CompletedPlannedTrialCount
        {
            get { lock (_sync) return _plannedRuns.Count(item => item.EndedAt.HasValue && item.Attempt == 1); }
        }

        public int CurrentTrialId
        {
            get { lock (_sync) return _currentRun?.TrialId ?? 0; }
        }

        public int CurrentGesture
        {
            get { lock (_sync) return _currentRun?.Gesture ?? -1; }
        }

        public int CurrentAttempt
        {
            get { lock (_sync) return _currentRun?.Attempt ?? 0; }
        }

        public DateTime? CurrentTrialStart
        {
            get { lock (_sync) return _currentRun?.StartedAt; }
        }

        public TimeSpan GetPhaseRemaining(DateTime now)
        {
            lock (_sync)
            {
                var duration = _phase switch
                {
                    GestureExperimentPhase.Countdown => GestureExperimentPlan.CountdownDuration,
                    GestureExperimentPhase.Recording => GestureExperimentPlan.RecordingDuration,
                    GestureExperimentPhase.Resting => GestureExperimentPlan.RestDuration,
                    _ => TimeSpan.Zero
                };
                return duration == TimeSpan.Zero
                    ? TimeSpan.Zero
                    : TimeSpan.FromTicks(Math.Max(0, (duration - (now - _phaseStartedAt)).Ticks));
            }
        }

        public void Begin(DateTime now)
        {
            lock (_sync)
            {
                if (_phase != GestureExperimentPhase.WaitingForTags)
                {
                    throw new InvalidOperationException("实验已经开始，不能重复启动。");
                }

                StartNextCountdown(now);
            }
        }

        public GestureExperimentPhase Advance(DateTime now)
        {
            lock (_sync)
            {
                if (_phase is GestureExperimentPhase.Paused or GestureExperimentPhase.Completed or GestureExperimentPhase.Ended)
                {
                    return _phase;
                }

                var elapsed = now - _phaseStartedAt;
                if (_phase == GestureExperimentPhase.Countdown && elapsed >= GestureExperimentPlan.CountdownDuration)
                {
                    if (_currentRun == null)
                    {
                        throw new InvalidOperationException("倒计时结束时缺少当前试次。");
                    }

                    _currentRun.StartedAt = now;
                    _phaseStartedAt = now;
                    _phase = GestureExperimentPhase.Recording;
                }
                else if (_phase == GestureExperimentPhase.Recording && elapsed >= GestureExperimentPlan.RecordingDuration)
                {
                    FinishCurrentRecording(now);
                    _phaseStartedAt = now;
                    _phase = GestureExperimentPhase.Resting;
                }
                else if (_phase == GestureExperimentPhase.Resting && elapsed >= GestureExperimentPlan.RestDuration)
                {
                    if (HasNextRun())
                    {
                        StartNextCountdown(now);
                    }
                    else
                    {
                        _phase = GestureExperimentPhase.Completed;
                    }
                }

                return _phase;
            }
        }

        public bool Pause(DateTime now)
        {
            lock (_sync)
            {
                if (_phase is not (GestureExperimentPhase.Countdown or GestureExperimentPhase.Recording or GestureExperimentPhase.Resting))
                {
                    return false;
                }

                _pausedAt = now;
                _phase = GestureExperimentPhase.Paused;
                return true;
            }
        }

        public bool Resume(DateTime now)
        {
            lock (_sync)
            {
                if (_phase != GestureExperimentPhase.Paused)
                {
                    return false;
                }

                _phaseStartedAt = _phaseStartedAt.Add(now - _pausedAt);
                _phase = _currentRun?.StartedAt.HasValue == true && _currentRun.EndedAt == null
                    ? GestureExperimentPhase.Recording
                    : GestureExperimentPhase.Countdown;

                if (_currentRun?.EndedAt.HasValue == true)
                {
                    _phase = GestureExperimentPhase.Resting;
                }

                return true;
            }
        }

        public bool InvalidateCurrentTrial()
        {
            lock (_sync)
            {
                if (_currentRun == null || _phase is GestureExperimentPhase.Completed or GestureExperimentPhase.Ended)
                {
                    return false;
                }

                _currentRun.IsValid = false;
                return true;
            }
        }

        public bool RequestRecapture()
        {
            lock (_sync)
            {
                if (_currentRun == null || _phase is GestureExperimentPhase.Completed or GestureExperimentPhase.Ended)
                {
                    return false;
                }

                _currentRun.IsValid = false;
                if (!_currentRun.RecaptureRequested)
                {
                    _currentRun.RecaptureRequested = true;
                    var retry = new TrialRun(_currentRun.TrialId, _currentRun.Gesture, _currentRun.Attempt + 1);
                    _retryRuns.Enqueue(retry);
                    _allRuns.Add(retry);
                }

                return true;
            }
        }

        public void End(DateTime now)
        {
            lock (_sync)
            {
                if (_phase == GestureExperimentPhase.Recording)
                {
                    FinishCurrentRecording(now);
                }

                _phase = GestureExperimentPhase.Ended;
            }
        }

        /// <summary>
        /// 在读写器回调线程中记录每一条原始上报，不经过 UI 去重或统计逻辑。
        /// </summary>
        public void CaptureRawRead(DateTime timestamp, string epc, double rssi, ushort antenna)
        {
            lock (_sync)
            {
                if (_phase != GestureExperimentPhase.Recording || _currentRun?.StartedAt is not DateTime trialStart)
                {
                    return;
                }

                var relativeTime = timestamp - trialStart;
                if (relativeTime < TimeSpan.Zero)
                {
                    relativeTime = TimeSpan.Zero;
                }

                // 定时器切换阶段存在极短调度延迟，严格截断到 5 s 采集窗口。
                if (relativeTime > GestureExperimentPlan.RecordingDuration)
                {
                    return;
                }

                var logicalEpc = _resolveEpc(epc?.Trim() ?? string.Empty);
                _rawReads.Add(new ExperimentRawRead(
                    SubjectId,
                    SessionId,
                    _currentRun.TrialId,
                    _currentRun.Attempt,
                    _currentRun.Gesture,
                    timestamp,
                    relativeTime,
                    epc ?? string.Empty,
                    ResolveChannel(logicalEpc),
                    rssi,
                    antenna,
                    GestureExperimentPlan.IsInValidWindow(relativeTime),
                    _currentRun.IsValid)
                    { LogicalEpc = logicalEpc });
            }
        }

        public IReadOnlyList<ExperimentRawRead> GetRawReadSnapshot()
        {
            lock (_sync) return _rawReads.ToArray();
        }

        public ExperimentExportResult Export(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                throw new ArgumentException("输出目录不能为空。", nameof(directory));
            }

            List<ExperimentRawRead> reads;
            List<TrialRunSnapshot> trials;
            lock (_sync)
            {
                trials = _allRuns.Select(TrialRunSnapshot.From).ToList();
                var validityByRun = trials.ToDictionary(item => (item.TrialId, item.Attempt), item => item.IsValid);
                reads = _rawReads
                    .Select(item => item with
                    {
                        IsTrialValid = validityByRun.TryGetValue((item.TrialId, item.Attempt), out var isValid) && isValid
                    })
                    .ToList();
            }

            Directory.CreateDirectory(directory);
            var fileStem = $"{SanitizeFileName(SubjectId)}_{SanitizeFileName(SessionId)}_{DateTime.Now:yyyyMMdd-HHmmss}";
            var rawCsvPath = Path.Combine(directory, $"{fileStem}_raw_reads.csv");
            var summaryCsvPath = Path.Combine(directory, $"{fileStem}_summary.csv");
            File.WriteAllText(rawCsvPath, BuildRawCsv(reads), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            File.WriteAllText(summaryCsvPath, BuildSummaryCsv(trials, reads), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return new ExperimentExportResult(rawCsvPath, summaryCsvPath, reads.Count, trials.Count(item => item.IsValid && item.EndedAt.HasValue));
        }

        private static string BuildRawCsv(IEnumerable<ExperimentRawRead> reads)
        {
            var builder = new StringBuilder();
            builder.AppendLine("subject_id,session_id,trial_id,attempt,gesture,timestamp,relative_time,EPC,channel,RSSI,antenna,is_valid_window,is_trial_valid,logical_epc");
            foreach (var item in reads.OrderBy(item => item.Timestamp))
            {
                builder.Append(Escape(item.SubjectId)).Append(',')
                    .Append(Escape(item.SessionId)).Append(',')
                    .Append(item.TrialId).Append(',')
                    .Append(item.Attempt).Append(',')
                    .Append(item.Gesture).Append(',')
                    .Append(item.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append(',')
                    .Append(item.RelativeTime.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
                    .Append(Escape(item.Epc)).Append(',')
                    .Append(Escape(item.Channel)).Append(',')
                    .Append(item.Rssi.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                    .Append(item.Antenna).Append(',')
                    .Append(item.IsValidWindow ? '1' : '0').Append(',')
                    .Append(item.IsTrialValid ? '1' : '0').Append(',')
                    .Append(Escape(item.LogicalEpc)).AppendLine();
            }

            return builder.ToString();
        }

        private static string BuildSummaryCsv(IEnumerable<TrialRunSnapshot> trials, IReadOnlyList<ExperimentRawRead> reads)
        {
            var builder = new StringBuilder();
            builder.AppendLine("trial_id,attempt,gesture,trial_start,valid_start,valid_end,trial_end,is_trial_valid,raw_read_count,valid_window_read_count");
            foreach (var trial in trials.OrderBy(item => item.TrialId).ThenBy(item => item.Attempt))
            {
                var trialReads = reads.Where(item => item.TrialId == trial.TrialId && item.Attempt == trial.Attempt).ToArray();
                builder.Append(trial.TrialId).Append(',')
                    .Append(trial.Attempt).Append(',')
                    .Append(trial.Gesture).Append(',')
                    .Append(FormatTime(trial.StartedAt)).Append(',')
                    .Append(FormatTime(trial.StartedAt?.Add(GestureExperimentPlan.ValidWindowStart))).Append(',')
                    .Append(FormatTime(trial.StartedAt?.Add(GestureExperimentPlan.ValidWindowEnd))).Append(',')
                    .Append(FormatTime(trial.EndedAt)).Append(',')
                    .Append(trial.IsValid ? '1' : '0').Append(',')
                    .Append(trialReads.Length).Append(',')
                    .Append(trialReads.Count(item => item.IsValidWindow)).AppendLine();
            }

            return builder.ToString();
        }

        private static string FormatTime(DateTime? value) => value?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? string.Empty;
        private static string Escape(string value) => $"\"{value.Replace("\"", "\"\"")}\"";

        private bool HasNextRun() => _retryRuns.Count > 0 || _nextPlannedIndex < _plannedRuns.Count;

        private void StartNextCountdown(DateTime now)
        {
            _currentRun = _retryRuns.Count > 0 ? _retryRuns.Dequeue() : _plannedRuns[_nextPlannedIndex++];
            _phaseStartedAt = now;
            _phase = GestureExperimentPhase.Countdown;
        }

        private void FinishCurrentRecording(DateTime now)
        {
            if (_currentRun?.EndedAt == null)
            {
                _currentRun!.EndedAt = now;
            }
        }

        private static string ValidateIdentifier(string value, string name)
        {
            var result = value?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(result))
            {
                throw new ArgumentException($"{name}不能为空。", name);
            }

            return result;
        }

        private static IReadOnlyList<ExperimentTagDefinition> ValidateTags(IReadOnlyList<ExperimentTagDefinition> tags)
        {
            if (tags == null)
            {
                throw new ArgumentNullException(nameof(tags));
            }

            if (tags.Count > 5)
            {
                throw new ArgumentException("最多只能绑定 5 个实验标签。", nameof(tags));
            }

            var validated = tags
                .Select(item => new ExperimentTagDefinition(
                    item.Channel.Trim(),
                    item.IsBlankEpc ? string.Empty : item.Epc.Trim().ToUpperInvariant(),
                    item.IsBlankEpc))
                .ToArray();
            if (validated.Any(item => string.IsNullOrWhiteSpace(item.Channel) || (!item.IsBlankEpc && string.IsNullOrWhiteSpace(item.Epc))) ||
                validated.Select(item => item.Channel).Distinct(StringComparer.OrdinalIgnoreCase).Count() != validated.Length ||
                validated.Where(item => !item.IsBlankEpc).Select(item => item.Epc).Distinct(StringComparer.OrdinalIgnoreCase).Count() != validated.Count(item => !item.IsBlankEpc) ||
                validated.Count(item => item.IsBlankEpc) > 1)
            {
                throw new ArgumentException("已绑定标签的名称和 EPC 都必须填写且不能重复；空白 EPC 标签最多只能绑定一个。", nameof(tags));
            }

            return validated;
        }

        private string ResolveChannel(string epc)
        {
            var normalizedEpc = epc?.Trim().ToUpperInvariant() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(normalizedEpc) && !string.IsNullOrWhiteSpace(_blankEpcChannel))
            {
                return _blankEpcChannel;
            }

            return _channelByEpc.TryGetValue(normalizedEpc, out var channel) ? channel : "未配置";
        }

        private static string SanitizeFileName(string value)
        {
            var invalid = Path.GetInvalidFileNameChars();
            return string.Concat(value.Select(character => invalid.Contains(character) ? '_' : character));
        }

        private sealed class TrialRun
        {
            public TrialRun(int trialId, int gesture, int attempt)
            {
                TrialId = trialId;
                Gesture = gesture;
                Attempt = attempt;
            }

            public int TrialId { get; }
            public int Gesture { get; }
            public int Attempt { get; }
            public DateTime? StartedAt { get; set; }
            public DateTime? EndedAt { get; set; }
            public bool IsValid { get; set; } = true;
            public bool RecaptureRequested { get; set; }
        }

        private readonly record struct TrialRunSnapshot(int TrialId, int Gesture, int Attempt, DateTime? StartedAt, DateTime? EndedAt, bool IsValid)
        {
            public static TrialRunSnapshot From(TrialRun run) => new(run.TrialId, run.Gesture, run.Attempt, run.StartedAt, run.EndedAt, run.IsValid);
        }
    }

    public readonly record struct ExperimentRawRead(
        string SubjectId,
        string SessionId,
        int TrialId,
        int Attempt,
        int Gesture,
        DateTime Timestamp,
        TimeSpan RelativeTime,
        string Epc,
        string Channel,
        double Rssi,
        ushort Antenna,
        bool IsValidWindow,
        bool IsTrialValid)
    {
        public string LogicalEpc { get; init; } = Epc;
    }

    public readonly record struct ExperimentExportResult(string RawCsvPath, string SummaryCsvPath, int RawReadCount, int CompletedValidTrialCount);

}
