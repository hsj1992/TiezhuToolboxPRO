using System.Collections.Frozen;

namespace TiezhuToolbox.Modules.Recommend;

/// <summary>一次评估持有同一版手动需求。发布后只读，修改原始配置不影响正在计算的请求。</summary>
public sealed class CustomDemandProfileSnapshot
{
    private readonly FrozenDictionary<string, IReadOnlyList<DemandProfile>> _all;
    private readonly FrozenDictionary<string, IReadOnlyList<DemandProfile>> _enabled;

    public long Version { get; }

    public CustomDemandProfileSnapshot(long version, IEnumerable<CustomDemandProfile> profiles)
    {
        Version = version;
        var captured = profiles.Select(profile =>
            (profile.SetCode, profile.Enabled, Profile: profile.ToDemandProfile())).ToArray();
        _all = Group(captured);
        _enabled = Group(captured.Where(profile => profile.Enabled));
    }

    internal IReadOnlyList<DemandProfile> GetProfiles(string setCode, bool includeDisabled = false)
        => (includeDisabled ? _all : _enabled).GetValueOrDefault(setCode) ?? Array.Empty<DemandProfile>();

    private static FrozenDictionary<string, IReadOnlyList<DemandProfile>> Group(
        IEnumerable<(string SetCode, bool Enabled, DemandProfile Profile)> profiles)
        => profiles.GroupBy(profile => profile.SetCode, StringComparer.Ordinal)
            .ToFrozenDictionary(group => group.Key,
                group => (IReadOnlyList<DemandProfile>)Array.AsReadOnly(group.Select(item => item.Profile).ToArray()),
                StringComparer.Ordinal);
}
