using DbMaster.Core.Storage;

namespace DbMaster.Core.Connections;

public sealed class ConnectionStore
{
    private readonly string _path;
    private readonly object _gate = new();
    public List<ConnectionProfile> Profiles { get; private set; } = new();

    public ConnectionStore(string? path = null)
    {
        _path = path ?? AppPaths.File("connections.json");
        Profiles = JsonStore.Load(_path, () => new List<ConnectionProfile>());
    }

    public void Upsert(ConnectionProfile profile)
    {
        lock (_gate)
        {
            var i = Profiles.FindIndex(p => p.Id == profile.Id);
            if (i >= 0) Profiles[i] = profile; else Profiles.Add(profile);
            Save();
        }
    }

    public void Remove(string id)
    {
        lock (_gate)
        {
            Profiles.RemoveAll(p => p.Id == id);
            Save();
        }
    }

    public void Save()
    {
        lock (_gate) JsonStore.Save(_path, Profiles);
    }
}
