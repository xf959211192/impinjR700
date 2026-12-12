using System.Text.Json;

namespace ImpinjR700
{
    // 每次修改生成一个新快照，采集中的实验可以继续使用开始时的规则。
    internal sealed class EpcMergeMap
    {
        public static EpcMergeMap Empty { get; } = new(Array.Empty<string[]>());

        private readonly string[][] _groups;
        private readonly Dictionary<string, string> _representativeByEpc = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string[]> _membersByRepresentative = new(StringComparer.OrdinalIgnoreCase);

        private EpcMergeMap(string[][] groups)
        {
            _groups = groups;
            foreach (var group in groups)
            {
                if (group.Length < 2 || string.IsNullOrWhiteSpace(group[0]))
                {
                    throw new ArgumentException("每个合并组至少需要两个 EPC，且代表 EPC 不能为空。");
                }

                _membersByRepresentative.Add(group[0], group);
                foreach (var epc in group)
                {
                    _representativeByEpc.Add(epc, group[0]);
                }
            }
        }

        public IEnumerable<string> Representatives => _membersByRepresentative.Keys;

        public string Resolve(string epc)
        {
            var key = epc.Trim();
            return _representativeByEpc.GetValueOrDefault(key, key);
        }

        public int GetMemberCount(string representative) =>
            _membersByRepresentative.TryGetValue(representative, out var members) ? members.Length : 1;

        public IEnumerable<string> GetMembers(string epc)
        {
            if (_membersByRepresentative.TryGetValue(Resolve(epc), out var members))
            {
                foreach (var member in members)
                {
                    yield return member;
                }
            }
            else
            {
                yield return epc;
            }
        }

        public EpcMergeMap Merge(IEnumerable<string> selectedEpcs, string? preferred)
        {
            var selected = selectedEpcs.Select(Resolve).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (selected.Count < 2)
            {
                return this;
            }

            var representative = preferred == null ? string.Empty : Resolve(preferred);
            if (representative.Length == 0 || !selected.Contains(representative))
            {
                representative = selected.Where(epc => epc.Length > 0).Order(StringComparer.Ordinal).First();
            }

            var members = selected.SelectMany(GetMembers)
                .Where(epc => !StringComparer.OrdinalIgnoreCase.Equals(epc, representative))
                .Order(StringComparer.Ordinal)
                .Prepend(representative)
                .ToArray();
            return new EpcMergeMap(_groups.Where(group => !selected.Contains(group[0])).Append(members).ToArray());
        }

        public EpcMergeMap Unmerge(IEnumerable<string> selectedEpcs)
        {
            var selected = selectedEpcs.Select(Resolve).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var groups = _groups.Where(group => !selected.Contains(group[0])).ToArray();
            return groups.Length == _groups.Length ? this : new EpcMergeMap(groups);
        }

        public static EpcMergeMap Load(string path)
        {
            if (!File.Exists(path))
            {
                return Empty;
            }

            var groups = JsonSerializer.Deserialize<string[][]>(File.ReadAllText(path))
                ?? throw new JsonException("缺少 EPC 合并配置。");
            if (groups.Any(group => group == null || group.Any(epc => epc == null || epc != epc.Trim())))
            {
                throw new JsonException("EPC 合并配置包含无效的成员。");
            }

            return new EpcMergeMap(groups);
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_groups));
                File.Move(temporaryPath, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
