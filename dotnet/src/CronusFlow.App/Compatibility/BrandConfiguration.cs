using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace CronusFlow.App.Compatibility;

/// <summary>
/// Configuration view that maps CronusFlow keys to the legacy StoryForge
/// prefix. Each key resolves to the CronusFlow value first and falls back to
/// the legacy value when the CronusFlow key is absent, so an installation can
/// migrate one setting at a time and roll back safely.
/// </summary>
public sealed class BrandConfiguration : IConfiguration, IConfigurationSection
{
    private const string Primary = "CronusFlow";
    private const string Legacy = "StoryForge";

    private readonly IConfiguration _inner;
    private readonly string _newPath;
    private readonly string _oldPath;
    private readonly string _key;
    private readonly bool _root;

    private BrandConfiguration(
        IConfiguration inner,
        string newPath,
        string oldPath,
        string key,
        bool root)
    {
        _inner = inner;
        _newPath = newPath;
        _oldPath = oldPath;
        _key = key;
        _root = root;
    }

    /// <summary>Wraps a configuration so CronusFlow sections fall back to StoryForge.</summary>
    public static IConfiguration Wrap(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new BrandConfiguration(configuration, string.Empty, string.Empty, string.Empty, true);
    }

    public string? this[string key]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(key);
            var (newKey, oldKey) = Resolve(key);
            var value = _inner[newKey];
            if (value is not null || newKey == oldKey)
            {
                return value;
            }

            return _inner[oldKey];
        }
        set
        {
            ArgumentNullException.ThrowIfNull(key);
            var (newKey, _) = Resolve(key);
            _inner[newKey] = value;
        }
    }

    public string Key => _root ? string.Empty : _key;

    public string Path => _root ? string.Empty : _newPath;

    public string? Value
    {
        get
        {
            if (_root)
            {
                return null;
            }

            var value = _inner[_newPath];
            if (value is not null || _newPath == _oldPath)
            {
                return value;
            }

            return _inner[_oldPath];
        }
        set
        {
            if (!_root)
            {
                _inner[_newPath] = value;
            }
        }
    }

    public IConfigurationSection GetSection(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_root)
        {
            var newPath = ToPrimary(key);
            return new BrandConfiguration(_inner, newPath, ToLegacy(newPath), LastSegment(newPath), false);
        }

        var newChild = ConfigurationPath.Combine(_newPath, key);
        var oldChild = _oldPath == _newPath
            ? newChild
            : ConfigurationPath.Combine(_oldPath, key);
        return new BrandConfiguration(_inner, newChild, oldChild, LastSegment(key), false);
    }

    public IEnumerable<IConfigurationSection> GetChildren()
    {
        if (_root)
        {
            var children = new Dictionary<string, IConfigurationSection>(StringComparer.OrdinalIgnoreCase);
            foreach (var child in _inner.GetChildren())
            {
                if (child.Key.Equals(Legacy, StringComparison.OrdinalIgnoreCase))
                {
                    if (!children.ContainsKey(Primary))
                    {
                        children[Primary] = new BrandConfiguration(
                            _inner, Primary, child.Path, Primary, false);
                    }

                    continue;
                }

                var oldPath = child.Key.Equals(Primary, StringComparison.OrdinalIgnoreCase)
                    ? Legacy
                    : child.Path;
                children[child.Key] = new BrandConfiguration(
                    _inner, child.Path, oldPath, child.Key, false);
            }

            return children.Values;
        }

        var result = new Dictionary<string, IConfigurationSection>(StringComparer.OrdinalIgnoreCase);
        var newSection = _inner.GetSection(_newPath);
        foreach (var child in newSection.GetChildren())
        {
            var key = child.Key;
            var newPath = ConfigurationPath.Combine(_newPath, key);
            var oldPath = _oldPath == _newPath
                ? newPath
                : ConfigurationPath.Combine(_oldPath, key);
            result[key] = new BrandConfiguration(_inner, newPath, oldPath, key, false);
        }

        if (!_oldPath.Equals(_newPath, StringComparison.OrdinalIgnoreCase))
        {
            var oldSection = _inner.GetSection(_oldPath);
            foreach (var child in oldSection.GetChildren())
            {
                if (result.ContainsKey(child.Key))
                {
                    continue;
                }

                var newPath = ConfigurationPath.Combine(_newPath, child.Key);
                result[child.Key] = new BrandConfiguration(
                    _inner, newPath, child.Path, child.Key, false);
            }
        }

        return result.Values;
    }

    public IChangeToken GetReloadToken() => _inner.GetReloadToken();

    private (string NewKey, string OldKey) Resolve(string key)
    {
        if (_root)
        {
            var newKey = ToPrimary(key);
            return (newKey, ToLegacy(newKey));
        }

        var newPath = ConfigurationPath.Combine(_newPath, key);
        var oldPath = _oldPath == _newPath
            ? newPath
            : ConfigurationPath.Combine(_oldPath, key);
        return (newPath, oldPath);
    }

    private static string ToPrimary(string path)
    {
        if (path.Equals(Legacy, StringComparison.OrdinalIgnoreCase))
        {
            return Primary;
        }

        return path.StartsWith(Legacy + ":", StringComparison.OrdinalIgnoreCase)
            ? Primary + path[Legacy.Length..]
            : path;
    }

    private static string ToLegacy(string path)
    {
        if (path.Equals(Primary, StringComparison.OrdinalIgnoreCase))
        {
            return Legacy;
        }

        return path.StartsWith(Primary + ":", StringComparison.OrdinalIgnoreCase)
            ? Legacy + path[Primary.Length..]
            : path;
    }

    private static string LastSegment(string path)
    {
        var index = path.LastIndexOf(':');
        return index < 0 ? path : path[(index + 1)..];
    }
}
