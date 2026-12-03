using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Composition;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AchievementsBooster.Helper;
using AchievementsBooster.Storage;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Helpers.Json;
using ArchiSteamFarm.Plugins.Interfaces;
using ArchiSteamFarm.Steam;
using SteamKit2;

namespace AchievementsBooster;

[Export(typeof(IPlugin))]
public sealed class AchievementsBoosterPlugin : IASF, IBot, IBotConnection, IBotModules, IBotSteamClient, IBotCommand, IGitHubPluginUpdates {

  private static readonly ConcurrentDictionary<Bot, Booster> Boosters = new();

  internal static BoosterGlobalConfig GlobalConfig { get; private set; } = new();

  internal static GlobalCache GlobalCache { get; private set; } = new();

  public string Name => BoosterShared.PluginName;

  public Version Version => BoosterShared.PluginVersion;

  public string RepositoryName => "omyto/ASF-AchievementsBooster";

  public Task OnLoaded(CancellationToken cancellationToken = default) {
    ASF.ArchiLogger.LogGenericInfo("** Achievements Booster | Automatically boosting achievements while farming cards **");
    GlobalCache? globalCache = GlobalCache.LoadFromDatabase();
    if (globalCache != null) {
      GlobalCache.Destroy();
      GlobalCache = globalCache;
    }
    GlobalCache.Init();
    return Task.CompletedTask;
  }

  internal static IBooster GetBooster(Bot bot, [CallerMemberName] string? callerMethodName = null) {
    ArgumentNullException.ThrowIfNull(bot);
    if (Boosters.TryGetValue(bot, out Booster? booster)) {
      return booster;
    }

    Logger.Shared.Warning(string.Format(CultureInfo.CurrentCulture, Messages.BoosterNotFound, bot.BotName), callerMethodName);
    return DummyBooster.Shared;
  }

  /** IASF */

  public Task OnASFInit(IReadOnlyDictionary<string, JsonElement>? additionalConfigProperties, CancellationToken cancellationToken = default) {
    if (additionalConfigProperties != null && additionalConfigProperties.Count > 0) {
      if (additionalConfigProperties.TryGetValue(BoosterShared.PluginName, out JsonElement configValue)) {
        BoosterGlobalConfig? config = configValue.ToJsonObject<BoosterGlobalConfig>();
        if (config != null) {
          config.Normalize(Logger.Shared);
          GlobalConfig = config;
        }
      }
    }
    return Task.CompletedTask;
  }

  /** IBot */

  public Task OnBotInit(Bot bot, CancellationToken cancellationToken = default) => Task.CompletedTask;

  public Task OnBotDestroy(Bot bot, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(bot);
    if (Boosters.TryRemove(bot, out Booster? booster)) {
      Logger.Shared.Trace($"Destroy booster for bot: {bot.BotName}");
      _ = booster.Stop();
    }
    return Task.CompletedTask;
  }

  /** IBotConnection */

  public Task OnBotDisconnected(Bot bot, EResult reason, CancellationToken cancellationToken = default) => GetBooster(bot).OnDisconnected(reason);

  public Task OnBotLoggedOn(Bot bot, CancellationToken cancellationToken = default) => GetBooster(bot).OnLoggedOn(bot);

  /** IBotModules */

  public Task OnBotInitModules(Bot bot, IReadOnlyDictionary<string, JsonElement>? additionalConfigProperties = null, CancellationToken cancellationToken = default)
    => GetBooster(bot).OnInitModules(additionalConfigProperties);

  /** IBotSteamClient */

  public Task OnBotSteamCallbacksInit(Bot bot, CallbackManager callbackManager, CancellationToken cancellationToken = default) => GetBooster(bot).OnSteamCallbacksInit(callbackManager);

  public Task<IReadOnlyCollection<ClientMsgHandler>?> OnBotSteamHandlersInit(Bot bot, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(bot);
    Booster booster = new(bot);
    if (Boosters.TryAdd(bot, booster)) {
      return Task.FromResult<IReadOnlyCollection<ClientMsgHandler>?>([booster.SteamClientHandler]);
    }

    Logger.Shared.Error(string.Format(CultureInfo.CurrentCulture, Messages.BoosterInitEror, bot.BotName));
    return Task.FromResult<IReadOnlyCollection<ClientMsgHandler>?>(null);
  }

  /** IBotCommand */
  public Task<string?> OnBotCommand(Bot bot, EBotUserAccess access, string message, string[] args, ulong steamID = 0, CancellationToken cancellationToken = default)
    => CommandsCoordinator.OnBotCommand(bot, access, message, args, steamID);
}
