#if DEBUG
#define DEBUG_DATA_DUMPER
#endif

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AchievementsBooster.Helper;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Localization;
using ArchiSteamFarm.Steam;
using ArchiSteamFarm.Steam.Interaction;

namespace AchievementsBooster;

internal static class CommandsCoordinator {

  internal static async Task<string?> OnBotCommand(Bot bot, EBotUserAccess access, string _/*message*/, string[] args, ulong steamID) {
    if (!Enum.IsDefined(access)) {
      throw new InvalidEnumArgumentException(nameof(access), (int) access, typeof(EBotUserAccess));
    }

    if (args == null || args.Length == 0) {
      return null;
    }

    switch (args[0].ToUpperInvariant()) {
      case "ABSTART":
        return args.Length == 1
          ? await ResponseStart(access, bot).ConfigureAwait(false)
          : await ResponseStart(access, Utilities.GetArgsAsText(args, 1, ","), steamID).ConfigureAwait(false);
      case "ABSTOP":
        return args.Length == 1
          ? await ResponseStop(access, bot).ConfigureAwait(false)
          : await ResponseStop(access, Utilities.GetArgsAsText(args, 1, ","), steamID).ConfigureAwait(false);
      case "ABSTATUS":
        return args.Length == 1
          ? await ResponseStatus(access, bot).ConfigureAwait(false)
          : await ResponseStatus(access, Utilities.GetArgsAsText(args, 1, ","), steamID).ConfigureAwait(false);
#if DEBUG_DATA_DUMPER
      case "DB":
      case "DEBUG":
        return await ResponseDebug(access, bot, args.Skip(1).Select(e => e.Trim()).ToArray()).ConfigureAwait(false);
#endif
      default:
        break;
    }
    return null;
  }

  // Generic

  private static async Task<string?> InvokeBot(EBotUserAccess access, Bot bot, string methodName, Type[]? types = null, object[]? parameters = null, EBotUserAccess accessRequired = EBotUserAccess.Master) {
    if (access < accessRequired) {
      return null;
    }

    if (AchievementsBoosterPlugin.GetBooster(bot) is not Booster booster) {
      return Commands.FormatStaticResponse(string.Format(CultureInfo.CurrentCulture, Messages.BoosterNotFound, bot.BotName));
    }

    MethodInfo? method = booster.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, types ?? Type.EmptyTypes);
    if (method != null) {
      string? response;
      object? result = method.Invoke(booster, parameters);
      response = result is Task<string> task ? await task.ConfigureAwait(false) : result as string;
      return bot.Commands.FormatBotResponse(response ?? "No response");
    }
    else {
      return Commands.FormatStaticResponse($"Method {methodName} not found");
    }
  }

  private static async Task<string?> InvokeBots(EBotUserAccess access, string botNames, ulong steamID, string methodName, Type[]? types = null, object[]? parameters = null, EBotUserAccess accessRequired = EBotUserAccess.Master) {
    ArgumentException.ThrowIfNullOrEmpty(botNames);

    HashSet<Bot>? bots = Bot.GetBots(botNames);

    if (bots == null || bots.Count == 0) {
      return access >= EBotUserAccess.Owner ? Commands.FormatStaticResponse(string.Format(CultureInfo.CurrentCulture, Strings.BotNotFound, botNames)) : null;
    }

    IList<string?> results = await Utilities.InParallel(bots.Select(bot => Task.Run(() => InvokeBot(Commands.GetProxyAccess(bot, access, steamID), bot, methodName, types, parameters, accessRequired)))).ConfigureAwait(false);

    List<string> responses = results.Where(result => !string.IsNullOrEmpty(result)).Select(result => result!).ToList();

    return responses.Count > 0 ? string.Join(Environment.NewLine, responses) : null;
  }

  // -- Debug data dumper
  private static async Task<string?> ResponseDebug(EBotUserAccess access, Bot bot, string[] args)
    => await InvokeBot(access, bot, nameof(Booster.Debug), [typeof(string[])], [args], EBotUserAccess.Master).ConfigureAwait(false);

  // -- Start

  private static async Task<string?> ResponseStart(EBotUserAccess access, Bot bot)
    => await InvokeBot(access, bot, nameof(Booster.Start), [typeof(uint)], [(uint) 0], EBotUserAccess.Master).ConfigureAwait(false);

  private static async Task<string?> ResponseStart(EBotUserAccess access, string botNames, ulong steamID = 0)
    => await InvokeBots(access, botNames, steamID, nameof(Booster.Start), [typeof(uint)], [(uint) 0], EBotUserAccess.Master).ConfigureAwait(false);

  // -- Stop

  private static async Task<string?> ResponseStop(EBotUserAccess access, Bot bot)
    => await InvokeBot(access, bot, nameof(Booster.Stop), null, null, EBotUserAccess.Master).ConfigureAwait(false);

  private static async Task<string?> ResponseStop(EBotUserAccess access, string botNames, ulong steamID = 0)
    => await InvokeBots(access, botNames, steamID, nameof(Booster.Stop), null, null, EBotUserAccess.Master).ConfigureAwait(false);

  // -- Status

  private static async Task<string?> ResponseStatus(EBotUserAccess access, Bot bot)
  => await InvokeBot(access, bot, nameof(Booster.GetStatus), null, null, EBotUserAccess.Master).ConfigureAwait(false);

  private static async Task<string?> ResponseStatus(EBotUserAccess access, string botNames, ulong steamID = 0)
    => await InvokeBots(access, botNames, steamID, nameof(Booster.GetStatus), null, null, EBotUserAccess.Master).ConfigureAwait(false);
}
