using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Venuekit;

internal sealed class Services
{
	[PluginService] public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
	[PluginService] public static ICommandManager CommandManager { get; private set; } = null!;
	[PluginService] public static IChatGui Chat { get; private set; } = null!;
	[PluginService] public static IPluginLog Log { get; private set; } = null!;
	[PluginService] public static IFramework Framework { get; private set; } = null!;
	[PluginService] public static IClientState ClientState { get; private set; } = null!;
	[PluginService] public static IObjectTable ObjectTable { get; private set; } = null!;
	[PluginService] public static ITargetManager TargetManager { get; private set; } = null!;
	[PluginService] public static IDataManager Data { get; private set; } = null!;
	[PluginService] public static ITextureProvider TextureProvider { get; private set; } = null!;
	[PluginService] public static Dalamud.Plugin.Services.IContextMenu ContextMenu { get; private set; } = null!;
}
