namespace DotNative.Plugins;

/// <summary>Identity of a generated channel contract: wire name, version and hash.</summary>
public sealed class NativeContract
{
    public NativeContract(string name, uint version, string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        Name = name;
        Version = version;
        Hash = hash;
        Id = NamedChannels.GetId(name, version);
    }

    public string Name { get; }
    public uint Version { get; }
    public string Hash { get; }
    public ChannelId Id { get; }

    internal ChannelId MetaId => NamedChannels.GetId(Name + "#contract", 1);
}
