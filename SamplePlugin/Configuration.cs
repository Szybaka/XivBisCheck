using System;
using Dalamud.Configuration;

namespace XivBisCheck;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 0;

    public string LastUrl { get; set; } = "";

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
