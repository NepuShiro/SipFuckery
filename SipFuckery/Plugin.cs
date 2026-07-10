using BepInEx;
using BepInEx.Logging;
using BepInEx.NET.Common;
using BepInExResoniteShim;
using BepInEx.Configuration;
using Elements.Core;
using FrooxEngine;
using BepisResoniteWrapper;
using Concentus.Enums;

namespace SipFuckery;

[ResonitePlugin(PluginMetadata.GUID, PluginMetadata.NAME, PluginMetadata.VERSION, PluginMetadata.AUTHORS, PluginMetadata.REPOSITORY_URL)]
[BepInDependency(BepInExResoniteShim.PluginMetadata.GUID, BepInDependency.DependencyFlags.HardDependency)]
public class Plugin : BasePlugin
{
    internal static new ManualLogSource Log = null!;

    internal static ConfigEntry<string> Username;
    internal static ConfigEntry<string> Password;
    internal static ConfigEntry<string> Server;
    internal static ConfigEntry<int> Port;

    internal static ConfigEntry<bool> GenerateConfig;
    internal static ConfigEntry<Uri> Ringtone;

    public override void Load()
    {
        Log = base.Log;

        Username = Config.Bind("General", "Username", "user", "Username for the SIP account.");
        Password = Config.Bind("General", "Password", "password", "Password for the SIP account.");
        Server = Config.Bind("General", "Server", "sip.example.com", "SIP server address.");
        Port = Config.Bind("General", "Port", 5060, "SIP server port.");

        GenerateConfig = Config.Bind("General", "Show Server Config UI", true, "Show Server Config UI");
        Ringtone = Config.Bind("General", "Ringtone", new Uri("resdb:///d372dd5aa0880066e4c7fcb4801298f403fc0e595ef8836c85b1214c53d07ba5.ogg"), "The Ringtone to use");

        Config.Bind("General", "Spawn SIPPhone", default(dummy), new ConfigDescription("Spawns the SIPPhone", null, SpawnPhoneWorld));

        ResoniteHooks.OnEngineReady += () => DevCreateNewForm.AddAction("Editor", "SIP Phone (Mod)", SpawnPhone);

        Log.LogInfo($"Plugin {PluginMetadata.GUID} is loaded!");
    }

    private static void SpawnPhoneWorld() => Engine.Current.WorldManager.FocusedWorld.RunSynchronously(() => SpawnPhone(Engine.Current.WorldManager.FocusedWorld.AddSlot("Sip Phone (Mod)")));
    private static void SpawnPhone(Slot slot)
    {
        _ = new SipPhoneWizard(slot)
        {
            Server = Server.Value,
            Username = Username.Value,
            Password = Password.Value,
            Port = Port.Value
        };
    }
}