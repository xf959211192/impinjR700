namespace ImpinjR700
{
    public partial class Form1
    {
        private readonly string _epcMergeFilePath;
        private readonly Dictionary<string, TagReadRecord> _latestReadByRawEpc = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _observedRawEpcs = new(StringComparer.OrdinalIgnoreCase);
        private EpcMergeMap _epcMerges = EpcMergeMap.Empty;

        private void ConfigureEpcMergeControls(FlowLayoutPanel panel)
        {
            try
            {
                _epcMerges = EpcMergeMap.Load(_epcMergeFilePath);
            }
            catch (Exception ex) when (IsEpcMergeFileError(ex))
            {
                Shown += (_, _) => AppendLog($"无法读取 EPC 合并设置：{ex.Message}");
            }

            var manageButton = new Button();
            ConfigureEpcSelectionActionButton(manageButton, "管理 EPC 合并…", (_, _) => ManageEpcMerges());
            panel.Controls.Add(manageButton);
            var viewButton = new Button();
            ConfigureEpcSelectionActionButton(viewButton, "查看合并组…", (_, _) => ShowEpcMergeGroups());
            panel.Controls.Add(viewButton);
            checkedListEpcSelection.Format += (_, args) =>
            {
                if (args.ListItem is string epc)
                {
                    var memberCount = _epcMerges.GetMemberCount(epc);
                    args.Value = memberCount > 1 ? $"{epc}（已合并 {memberCount} 个）"
                        : epc.Length == 0 ? "（空白 EPC 标签）" : epc;
                }
            };
        }

        private void ShowEpcMergeGroups()
        {
            using var dialog = new EpcMergeGroupsDialog(_epcMerges, checkedListEpcSelection.SelectedItem as string)
            {
                Font = Font
            };
            dialog.ShowDialog(this);
        }

        private static bool IsEpcMergeFileError(Exception ex) =>
            ex is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException;

        private void ManageEpcMerges()
        {
            if (_gestureExperimentForm?.HasActiveExperiment == true)
            {
                MessageBox.Show(this, "请先结束手势实验，再修改 EPC 合并设置。", "EPC 合并");
                return;
            }

            using var dialog = new EpcMergeDialog(_epcMerges, _observedRawEpcs) { Font = Font };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                CommitEpcMerges(dialog.Result);
            }
        }

        private void CommitEpcMerges(EpcMergeMap next)
        {
            try
            {
                next.Save(_epcMergeFilePath);
            }
            catch (Exception ex) when (IsEpcMergeFileError(ex))
            {
                MessageBox.Show(this, $"无法保存 EPC 合并设置：{ex.Message}", "EPC 合并");
                return;
            }

            var updatedSelection = MapEpcFilterSelection(next);
            ApplyEpcMerges(next, updatedSelection);
            AppendLog("已更新 EPC 合并设置。");
        }

        private HashSet<string> MapEpcFilterSelection(EpcMergeMap next)
        {
            var selected = checkedListEpcSelection.CheckedItems.Cast<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var isBlacklist = GetCurrentEpcFilterMode() == EpcFilterMode.Blacklist;
            var knownEpcs = _observedRawEpcs.Concat(selected.SelectMany(_epcMerges.GetMembers))
                .Concat(_epcMerges.Representatives.SelectMany(_epcMerges.GetMembers));
            // 合并后，只要有一个成员此前可见，合并组就仍可见。
            return knownEpcs.GroupBy(next.Resolve, StringComparer.OrdinalIgnoreCase)
                .Where(group => isBlacklist
                    ? group.All(rawEpc => selected.Contains(_epcMerges.Resolve(rawEpc)))
                    : group.Any(rawEpc => selected.Contains(_epcMerges.Resolve(rawEpc))))
                .Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private void ApplyEpcMerges(EpcMergeMap next, HashSet<string> selected)
        {
            _epcMerges = next;
            _tagIndex.Clear();
            foreach (var rawRead in _latestReadByRawEpc.Values)
            {
                var epc = next.Resolve(rawRead.RawEpc);
                UpdateLogicalTag(rawRead.WithLogicalEpc(epc), rawRead.ReadCount);
            }

            RefreshEpcSelectionList(selected);
            RefreshSelectedPlotEpcsCache();

            // 从仍保留的原始 EPC 重放每条历史记录，合并与取消合并都不丢失采样。
            lock (_cacheLock)
            {
                var history = _readHistoryBinding
                    .Select(record => record.WithLogicalEpc(next.Resolve(record.RawEpc)))
                    .ToArray();
                _readHistoryBinding.RaiseListChangedEvents = false;
                try
                {
                    for (var index = 0; index < history.Length; index++)
                    {
                        _readHistoryBinding[index] = history[index];
                    }
                }
                finally
                {
                    _readHistoryBinding.RaiseListChangedEvents = true;
                }

                _latestRecordByPlotSeries.Clear();
                _maxRssiSamples.Clear();
                IEnumerable<TagReadRecord> chronological = history;
                if (_readHistorySortDescending)
                {
                    chronological = history.Reverse();
                }

                foreach (var record in chronological)
                {
                    AppendCurrentMaxRssiSample(record);
                }
            }

            _readHistoryBinding.ResetBindings();
            OnEpcSelectionCriteriaChanged();
            ForceStatisticsRefresh();
        }

        private bool AddTagSample(PendingTagReportItem item, List<TagReadRecord> newRecords, bool simulated = false)
        {
            var rawKey = item.Epc.Trim();
            // 被筛选挡住的标签也要出现在候选列表，便于之后修改黑白名单。
            var discovered = _observedRawEpcs.Add(rawKey);
            var epc = _epcMerges.Resolve(rawKey);
            if (!ShouldCacheRecord(epc))
            {
                return discovered;
            }

            _latestReadByRawEpc.TryGetValue(rawKey, out var previous);
            var previousCount = previous?.ReadCount ?? 0;
            var count = (int)item.ReportedCount;
            if (!simulated)
            {
                // 逐条上报的读取至少计一次，成员 EPC 各自计数后再汇总。
                count = Math.Max(count, previousCount == int.MaxValue ? int.MaxValue : previousCount + 1);
            }

            var firstSeen = previous != null && previous.FirstSeen < item.FirstSeen ? previous.FirstSeen : item.FirstSeen;
            var record = new TagReadRecord(epc, item.AntennaPort, FormatAntenna(item.AntennaPort),
                item.Rssi, item.Phase, count, firstSeen, item.LastSeen, item.Epc);
            var latest = previous != null && previous.LastSeen > record.LastSeen ? previous : record;
            _latestReadByRawEpc[rawKey] = ReferenceEquals(latest, record)
                ? record
                : latest.WithReadCountAndFirstSeen(count, firstSeen);
            var isNewTag = UpdateLogicalTag(record, count - previousCount);

            AppendCurrentMaxRssiSample(record);
            newRecords.Add(record);
            return discovered || isNewTag;
        }

        private bool UpdateLogicalTag(TagReadRecord record, int countChange)
        {
            var isNew = !_tagIndex.TryGetValue(record.Epc, out var tag);
            if (tag == null)
            {
                tag = new TagViewModel(record.Epc) { FirstSeen = record.FirstSeen };
                _tagIndex.Add(record.Epc, tag);
            }

            if (record.FirstSeen < tag.FirstSeen)
            {
                tag.FirstSeen = record.FirstSeen;
            }

            if (record.LastSeen >= tag.LastSeen)
            {
                tag.LastSeen = record.LastSeen;
                tag.Antenna = record.Antenna;
                tag.Rssi = record.Rssi;
                tag.Phase = record.Phase;
            }

            tag.ReadCount = (int)Math.Clamp((long)tag.ReadCount + countChange, 0, int.MaxValue);
            return isNew;
        }
    }
}
