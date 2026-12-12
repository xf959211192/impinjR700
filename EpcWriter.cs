using Impinj.OctaneSdk;

namespace ImpinjR700
{
    internal readonly record struct EpcWriteTarget(string Epc, ushort Pc, string? Tid);
    internal readonly record struct EpcWriteRequest(string Epc, string? Password);

    internal sealed class EpcWriter(ImpinjReader reader)
    {
        private static readonly TimeSpan ScanTime = TimeSpan.FromMilliseconds(1500);
        private static readonly TimeSpan WriteTimeout = TimeSpan.FromMilliseconds(3500);
        private const ushort WriteOpId = 1;

        public EpcWriteTarget Scan(ushort antenna) =>
            WithTemporarySettings(antenna, ScanTime, () => GetSingleTag(Inventory(antenna)));

        public void WriteAndVerify(ushort antenna, EpcWriteTarget expected, EpcWriteRequest request)
        {
            request = ParseRequest(expected, request.Epc, request.Password ?? "");
            WithTemporarySettings(antenna, WriteTimeout, () =>
            {
                var actual = GetSingleTag(Inventory(antenna));
                if (actual.Epc != expected.Epc || actual.Pc != expected.Pc || (expected.Tid != null && expected.Tid != actual.Tid))
                {
                    throw new InvalidOperationException("标签与之前扫描的结果不一致。本次未发出写入，请重新扫描。");
                }

                var writeResult = ExecuteWrite(CreateWriteSequence(antenna, actual, request));
                if (writeResult.Result != WriteResultStatus.Success || writeResult.NumWordsWritten != request.Epc.Length / 4)
                {
                    throw new InvalidOperationException($"读写器报告 {writeResult.Result}，写入 {writeResult.NumWordsWritten} 字。"
                        + "标签可能已部分改写，请重新扫描确认当前 EPC。");
                }

                try
                {
                    var verified = GetSingleTag(Inventory(antenna));
                    if (verified.Epc != request.Epc || verified.Pc != actual.Pc ||
                        (actual.Tid != null && verified.Tid != actual.Tid))
                    {
                        throw new InvalidOperationException("回读的 EPC、PC 或可用 TID 与预期不符。");
                    }
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"读写器报告写入完成，但回读未通过。{ex.Message} 请重新扫描后核对。", ex);
                }

                return true;
            });
        }

        internal static EpcWriteRequest ParseRequest(EpcWriteTarget target, string newEpc, string password)
        {
            var epc = NormalizeHex(newEpc);
            if (!IsValidEpc(target.Epc, target.Pc))
            {
                throw new ArgumentException("目标 EPC 为空或长度与标签 PC 不符，请重新扫描。");
            }

            if (epc.Length != target.Epc.Length || !epc.All(Uri.IsHexDigit))
            {
                throw new ArgumentException($"新 EPC 必须是 {target.Epc.Length} 个十六进制字符，可带空格。");
            }
            if (epc == target.Epc)
            {
                throw new ArgumentException("新 EPC 与原 EPC 相同。");
            }

            var accessPassword = NormalizeHex(password);
            if (accessPassword.Length != 0 && (accessPassword.Length != 8 || !accessPassword.All(Uri.IsHexDigit)))
            {
                throw new ArgumentException("访问密码应为 8 个十六进制字符，或留空。");
            }

            return new EpcWriteRequest(epc, accessPassword.Length == 0 ? null : accessPassword);
        }

        internal static TagOpSequence CreateWriteSequence(ushort antenna, EpcWriteTarget target, EpcWriteRequest request)
        {
            var sequence = new TagOpSequence
            {
                AntennaId = antenna,
                SequenceStopTrigger = SequenceTriggerType.ExecutionCount,
                ExecutionCount = 1
            };
            var serialTid = GetSerializedTid(target.Tid);
            sequence.TargetTag.MemoryBank = serialTid != null ? MemoryBank.Tid : MemoryBank.Epc;
            // 没有完整序列号时，匹配 PC 和整个原 EPC，避免误匹配更长 EPC 的前缀。
            sequence.TargetTag.BitPointer = serialTid != null ? (ushort)0 : (ushort)16;
            sequence.TargetTag.Data = serialTid ?? $"{target.Pc:X4}{target.Epc}";
            var write = new TagWriteOp
            {
                Id = WriteOpId,
                MemoryBank = MemoryBank.Epc,
                WordPointer = WordPointers.Epc,
                Data = TagData.FromHexString(request.Epc)
            };
            if (request.Password is { } password)
            {
                write.AccessPassword = TagData.FromHexString(password);
            }
            sequence.Ops.Add(write);
            return sequence;
        }

        internal static string? GetSerializedTid(string? rawTid)
        {
            var tid = NormalizeHex(rawTid ?? "");
            if (tid.Length < 24 || !tid.All(Uri.IsHexDigit) || !tid.StartsWith("E2", StringComparison.Ordinal) ||
                (Convert.ToInt32(tid.Substring(2, 2), 16) & 0x80) == 0)
            {
                return null;
            }

            var header = Convert.ToInt32(tid.Substring(8, 4), 16);
            var serialParts = header >> 13;
            var requiredLength = 24 + (serialParts - 1) * 4;
            return serialParts > 0 && tid.Length >= requiredLength ? tid[..requiredLength] : null;
        }

        internal static EpcWriteTarget GetSingleTag(IEnumerable<EpcWriteTarget> candidates)
        {
            var tags = candidates.Distinct().Take(2).ToArray();
            if (tags.Length != 1)
            {
                throw new InvalidOperationException(tags.Length == 0 ? "所选天线未读到标签。"
                    : "扫描到多个标签或多个身份，请只保留一张标签后重试。");
            }
            if (!IsValidEpc(tags[0].Epc, tags[0].Pc))
            {
                throw new InvalidOperationException("标签的 EPC 为空或长度与 PC 不符。");
            }
            return tags[0];
        }

        internal static Settings CreateTemporarySettings(Settings original, ushort antenna, TimeSpan duration)
        {
            if (antenna is < 1 or > 4)
            {
                throw new ArgumentOutOfRangeException(nameof(antenna), "请选择 1–4 号天线。");
            }

            var temporary = Settings.FromXmlString(original.ToXmlString());
            temporary.AutoStart.Mode = AutoStartMode.None;
            // 即使应用在操作过程中断开，读写器上的这一轮盘存也会自行停止。
            temporary.AutoStop.Mode = AutoStopMode.Duration;
            temporary.AutoStop.DurationInMs = (uint)duration.TotalMilliseconds + 500;
            temporary.Antennas.DisableAll();
            var selectedAntenna = temporary.Antennas.GetAntenna(antenna)
                ?? throw new InvalidOperationException($"读写器没有天线端口 {antenna}。");
            selectedAntenna.IsEnabled = true;
            temporary.Filters.Mode = TagFilterMode.None;
            temporary.Session = 0;
            temporary.SearchMode = SearchMode.DualTarget;
            temporary.Report.Mode = ReportMode.Individual;
            temporary.Report.IncludeAntennaPortNumber = true;
            temporary.Report.IncludePcBits = true;
            temporary.Report.IncludeFastId = true;
            return temporary;
        }

        private T WithTemporarySettings<T>(ushort antenna, TimeSpan duration, Func<T> action)
        {
            if (!reader.IsConnected || reader.QueryStatus().IsSingulating)
            {
                throw new InvalidOperationException("请确认读写器已连接且已停止盘存。");
            }

            var original = reader.QuerySettings();
            var temporary = CreateTemporarySettings(original, antenna, duration);
            Exception? operationError = null;
            try
            {
                reader.ApplySettingsWithoutFactoryReset(temporary);
                return action();
            }
            catch (Exception ex)
            {
                operationError = ex;
                throw;
            }
            finally
            {
                try
                {
                    reader.ApplySettingsWithoutFactoryReset(original);
                }
                catch (Exception ex)
                {
                    throw new EpcReaderCleanupException("无法恢复读写器原配置。请重新连接读写器并扫描标签确认当前 EPC。", operationError, ex);
                }
            }
        }

        private IReadOnlyCollection<EpcWriteTarget> Inventory(ushort antenna)
        {
            var observed = new HashSet<EpcWriteTarget>();
            var sync = new object();
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnTags(ImpinjReader _, TagReport report)
            {
                lock (sync)
                {
                    foreach (Tag tag in report)
                    {
                        if (tag.AntennaPortNumber == antenna && observed.Count < 2)
                        {
                            var tid = tag.IsFastIdPresent ? GetSerializedTid(tag.Tid?.ToHexString()) : null;
                            var target = new EpcWriteTarget(NormalizeHex(tag.Epc.ToHexString()), tag.IsPcBitsPresent ? tag.PcBits : (ushort)0, tid);
                            // 部分上报没有 FastID。相同 EPC/PC 且 TID 缺失的记录不视为另一个身份。
                            var noTid = target with { Tid = null };
                            if (tid != null)
                            {
                                observed.Remove(noTid);
                            }
                            else if (observed.Any(previous => previous.Epc == target.Epc && previous.Pc == target.Pc))
                            {
                                continue;
                            }
                            observed.Add(target);
                        }
                    }

                    if (observed.Count >= 2)
                    {
                        done.TrySetResult(true);
                    }
                }
            }

            void OnLost(ImpinjReader _) => done.TrySetException(new InvalidOperationException("扫描时读写器连接断开。"));
            reader.TagsReported += OnTags;
            reader.ConnectionLost += OnLost;
            try
            {
                reader.Start();
                try
                {
                    done.Task.WaitAsync(ScanTime).GetAwaiter().GetResult();
                }
                catch (TimeoutException)
                {
                    // 等完整个扫描窗口，让其它标签也有机会被读到。
                }
            }
            finally
            {
                try
                {
                    StopInventory();
                }
                finally
                {
                    reader.TagsReported -= OnTags;
                    reader.ConnectionLost -= OnLost;
                }
            }

            lock (sync)
            {
                return observed.ToArray();
            }
        }

        private TagWriteOpResult ExecuteWrite(TagOpSequence sequence)
        {
            var completed = new TaskCompletionSource<TagWriteOpResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnComplete(ImpinjReader _, TagOpReport report)
            {
                foreach (TagOpResult result in report)
                {
                    if (result is TagWriteOpResult write && write.SequenceId == sequence.Id && write.OpId == WriteOpId)
                    {
                        completed.TrySetResult(write);
                    }
                }
            }

            void OnLost(ImpinjReader _) => completed.TrySetException(new InvalidOperationException("写入期间断线，标签状态待核对。"));
            reader.TagOpComplete += OnComplete;
            reader.ConnectionLost += OnLost;
            var addAttempted = false;
            var startAttempted = false;
            try
            {
                addAttempted = true;
                reader.AddOpSequence(sequence);
                startAttempted = true;
                reader.Start();
                return completed.Task.WaitAsync(WriteTimeout).GetAwaiter().GetResult();
            }
            catch (TimeoutException ex)
            {
                throw new InvalidOperationException("未收到写入结果。标签可能已改写，请重新扫描核对当前 EPC。", ex);
            }
            catch (OctaneSdkException ex) when (startAttempted)
            {
                throw new InvalidOperationException("启动写入时通信异常。请重新扫描核对当前 EPC。", ex);
            }
            finally
            {
                reader.TagOpComplete -= OnComplete;
                reader.ConnectionLost -= OnLost;

                try
                {
                    if (startAttempted)
                    {
                        StopInventory();
                    }
                }
                finally
                {
                    // 已执行一次的序列由读写器移除；其他情况显式删除，避免以后又触发写入。
                    if (addAttempted && !completed.Task.IsCompletedSuccessfully)
                    {
                        try
                        {
                            reader.DeleteOpSequence(sequence.Id);
                        }
                        catch (OctaneSdkException ex) when (ex.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase))
                        {
                            // 序列已不存在。
                        }
                        catch (Exception ex)
                        {
                            throw new EpcReaderCleanupException("无法确认临时写入任务已清理。请重新连接读写器，扫描确认标签状态。", null, ex);
                        }
                    }
                }
            }
        }

        private void StopInventory()
        {
            try
            {
                if (!reader.IsConnected)
                {
                    throw new InvalidOperationException("读写器已断开。");
                }
                if (reader.QueryStatus().IsSingulating)
                {
                    reader.Stop();
                }
            }
            catch (Exception ex)
            {
                throw new EpcReaderCleanupException("无法确认临时盘存已停止。请重新连接并核对标签状态。", cleanup: ex);
            }
        }

        private static string NormalizeHex(string input) =>
            string.Concat(input.Where(ch => !char.IsWhiteSpace(ch))).ToUpperInvariant();

        private static bool IsValidEpc(string epc, ushort pc) =>
            epc.Length is >= 4 and <= 124 && epc.Length == (pc >> 11) * 4 && epc.All(Uri.IsHexDigit);
    }

    internal sealed class EpcReaderCleanupException(string message, Exception? operation = null, Exception? cleanup = null)
        : Exception(operation == null ? message : $"{operation.Message}\n{message}", cleanup);
}
