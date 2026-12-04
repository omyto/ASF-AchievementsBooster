using System.Collections;
using System.Composition;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using ArchiSteamFarm.Plugins.Interfaces;
using ProtoBuf;
using SteamKit2;
using SteamKit2.Internal;

namespace AchievementsBooster.Tools;

[Export(typeof(IPlugin))]
public sealed class TrimSmokeProbe : IASF {
  private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.NonPublic;
  private const BindingFlags StaticMembers = BindingFlags.Static | BindingFlags.NonPublic;

  public string Name => nameof(TrimSmokeProbe);
  public Version Version => new(1, 0, 0, 0);

  public Task OnLoaded(CancellationToken cancellationToken = default) => Task.CompletedTask;

  [SuppressMessage("Globalization", "CA1303:Do not pass literals as localized parameters", Justification = "The smoke test runner reads a stable, non-localized probe status from stdout.")]
  public async Task OnASFInit(IReadOnlyDictionary<string, JsonElement>? additionalConfigProperties, CancellationToken cancellationToken = default) {
    string test = "locating the loaded plugin";
    try {
      Assembly plugin = AppDomain.CurrentDomain.GetAssemblies().Single(assembly => assembly.GetName().Name == "AchievementsBooster");
      Type loggerType = plugin.GetType("AchievementsBooster.Helper.Logger", throwOnError: true)!;
      object logger = loggerType.GetField("Shared", StaticMembers)!.GetValue(null)!;

      // The client only receives synthetic packets. It never connects to Steam.
      SteamClient client = new(SteamConfiguration.Create(static _ => { }), Name);

      test = "playing-session callbacks";
      await CheckPlayingSession(client, plugin, logger, cancellationToken).ConfigureAwait(false);
      Console.WriteLine("TRIM-SMOKE playing-session callbacks passed");

      test = "user stats callbacks and payload";
      await CheckUserStats(client, plugin, logger, cancellationToken).ConfigureAwait(false);
      Console.WriteLine("TRIM-SMOKE user stats callbacks and payload passed");

      SteamUnifiedMessages unified = client.GetHandler<SteamUnifiedMessages>()!;
      Player player = unified.CreateService<Player>();
      test = "achievement RPC responses";
      await CheckRpc<CPlayer_GetGameAchievements_Request, CPlayer_GetGameAchievements_Response>(
        client, unified, player, "Player.GetGameAchievements#1", new() { appid = 1 }, cancellationToken
      ).ConfigureAwait(false);
      await CheckRpc<CPlayer_GetAchievementsProgress_Request, CPlayer_GetAchievementsProgress_Response>(
        client, unified, player, "Player.GetAchievementsProgress#1", new() { steamid = 1 }, cancellationToken
      ).ConfigureAwait(false);
      Console.WriteLine("TRIM-SMOKE achievement RPC responses passed");

      Console.WriteLine("TRIM-SMOKE PASS");
    }
    catch (Exception exception) {
      Console.WriteLine(exception.ToString());
      Console.WriteLine($"TRIM-SMOKE FAIL: {test}");
    }
  }

  [SuppressMessage("Usage", "CA1816:Dispose methods should call GC.SuppressFinalize", Justification = "The fixture bypasses the constructor and has no resources for the finalizer to release.")]
  private static async Task CheckPlayingSession(SteamClient client, Assembly plugin, object logger, CancellationToken cancellationToken) {
    Type boosterType = plugin.GetType("AchievementsBooster.Booster", throwOnError: true)!;
    // An idle fixture exercises the callback without constructing an ASF bot or issuing commands.
    object booster = RuntimeHelpers.GetUninitializedObject(boosterType);
    GC.SuppressFinalize(booster);
    boosterType.GetField("<Logger>k__BackingField", InstanceMembers)!.SetValue(booster, logger);
    MethodInfo onSessionState = boosterType.GetMethod("OnPlayingSessionState", InstanceMembers)!;

    foreach (bool blocked in new[] { true, false }) {
      ClientMsgProtobuf<CMsgClientPlayingSessionState> message = new(EMsg.ClientPlayingSessionState, SteamKitProtobuf.Model);
      message.Body.playing_blocked = blocked;
      client.GetHandler<SteamUser>()!.HandleMsg(Packet(message));
      CallbackMsg callback = await WaitForCallback(client, cancellationToken).ConfigureAwait(false);
      if (callback is not SteamUser.PlayingSessionStateCallback session || session.PlayingBlocked != blocked) {
        throw new InvalidOperationException("Unexpected playing-session callback.");
      }
      onSessionState.Invoke(booster, [session]);
    }
  }

  private static async Task CheckUserStats(SteamClient client, Assembly plugin, object logger, CancellationToken cancellationToken) {
    Type handlerType = plugin.GetType("AchievementsBooster.Handler.SteamClientHandler", throwOnError: true)!;
    ClientMsgHandler handler = (ClientMsgHandler) Activator.CreateInstance(handlerType, InstanceMembers, null, [null, logger], null)!;
    client.AddHandler(handler);

    ClientMsgProtobuf<CMsgClientGetUserStatsResponse> read = new(EMsg.ClientGetUserStatsResponse, SteamKitProtobuf.Model) {
      TargetJobID = client.GetNextJobID()
    };
    read.Body.eresult = (int) EResult.OK;
    // Binary KeyValue fixture with achievement bit 0 under stat 7.
    read.Body.schema = Encoding.ASCII.GetBytes("\0root\0\0stats\0\0" + "7\0\u0001type\0" + "4\0\0bits\0\0" + "0\0\u0001name\0SYNTHETIC\0\b\b\b\b\b\b");
    read.Body.stats.Add(new CMsgClientGetUserStatsResponse.Stats { stat_id = 7, stat_value = 0 });
    handler.HandleMsg(Packet(read));
    CallbackMsg readCallback = await CheckStatsCallback(client, read.TargetJobID, "GetUserStatsResponseCallback", cancellationToken).ConfigureAwait(false);
    object parsed = readCallback.GetType().GetMethod("ParseResponse", InstanceMembers)!.Invoke(readCallback, [logger])!;
    IList stats = (IList) parsed.GetType().GetProperty("StatDatas", InstanceMembers)!.GetValue(parsed)!;
    if (stats.Count != 1 || stats[0] is not object stat || !Equals(stat.GetType().GetProperty("APIName")!.GetValue(stat), "SYNTHETIC")) {
      throw new InvalidOperationException("The plugin did not parse the synthetic achievement.");
    }

    Type statsUtils = plugin.GetType("AchievementsBooster.Helper.UserStatsUtils", throwOnError: true)!;
    IEnumerable updates = (IEnumerable) statsUtils.GetMethod("GetStatsToSet", StaticMembers)!
      .Invoke(null, [new List<CMsgClientStoreUserStats2.Stats>(), stat, true])!;
    CMsgClientStoreUserStats2.Stats update = updates.Cast<CMsgClientStoreUserStats2.Stats>().Single();
    if (update.stat_id != 7 || update.stat_value != 1) {
      throw new InvalidOperationException("The plugin generated the wrong user stats update.");
    }

    ClientMsgProtobuf<CMsgClientStoreUserStatsResponse> store = new(EMsg.ClientStoreUserStatsResponse, SteamKitProtobuf.Model) {
      TargetJobID = client.GetNextJobID()
    };
    store.Body.eresult = (int) EResult.OK;
    handler.HandleMsg(Packet(store));
    _ = await CheckStatsCallback(client, store.TargetJobID, "StoreUserStatsResponseCallback", cancellationToken).ConfigureAwait(false);
  }

  private static async Task<CallbackMsg> CheckStatsCallback(SteamClient client, JobID jobId, string name, CancellationToken cancellationToken) {
    CallbackMsg callback = await WaitForCallback(client, cancellationToken).ConfigureAwait(false);
    Type type = callback.GetType();
    if ((ulong) callback.JobID != (ulong) jobId || type.Name != name || type.GetProperty("Success", InstanceMembers)!.GetValue(callback) is not true) {
      throw new InvalidOperationException($"Unexpected {name}.");
    }
    return callback;
  }

  private static async Task CheckRpc<TRequest, TResponse>(SteamClient client, SteamUnifiedMessages unified, Player player, string endpoint, TRequest request, CancellationToken cancellationToken)
    where TRequest : IExtensible, new()
    where TResponse : IExtensible, new() {
    JobID jobId = unified.SendMessage<TRequest, TResponse>(endpoint, request, player.Model).JobID;
    ClientMsgProtobuf<TResponse> response = new(EMsg.ServiceMethodResponse, player.Model) { TargetJobID = jobId };
    response.Header.Proto.target_job_name = endpoint;
    response.Header.Proto.eresult = (int) EResult.OK;
    unified.HandleMsg(Packet(response));

    CallbackMsg callback = await WaitForCallback(client, cancellationToken).ConfigureAwait(false);
    if (callback is not SteamUnifiedMessages.ServiceMethodResponse<TResponse> result || result.Result != EResult.OK || (ulong) result.JobID != (ulong) jobId) {
      throw new InvalidOperationException($"Unexpected response to {endpoint}.");
    }
  }

  private static PacketClientMsgProtobuf Packet(IClientMsg message) => new(message.MsgType, message.Serialize());

  private static async Task<CallbackMsg> WaitForCallback(SteamClient client, CancellationToken cancellationToken) {
    using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    timeout.CancelAfter(TimeSpan.FromSeconds(3));
    return await client.WaitForCallbackAsync(timeout.Token).ConfigureAwait(false);
  }
}
