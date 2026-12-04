using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ArchiSteamFarm.Localization;
using SteamKit2;
using SteamKit2.Internal;

namespace AchievementsBooster.Helper;

/// Copyright (c) Rudokhvist
/// Modified by omyto
/// This source code was referenced from https://github.com/CatPoweredPlugins/ASFAchievementManager
/// Special thanks to Rudokhvist

public sealed class StatData {
  public uint StatNum { get; set; }
  public int BitNum { get; set; }
  public bool IsSet { get; set; }
  public bool Restricted { get; set; }
  public uint Dependancy { get; set; }
  public uint DependancyValue { get; set; }
  public string? DependancyName { get; set; }
  public string? Name { get; set; }
  public uint StatValue { get; set; }
  public string APIName { get; set; } = string.Empty;
  public double Percentage { get; set; }

  internal bool HasUnsupportedProgress { get; set; }
  internal bool UpdateDependency { get; set; }
  internal bool CanUnlock => !IsSet && !Restricted && !HasUnsupportedProgress;
}

internal static class UserStatsUtils {

  internal static List<StatData>? ParseResponse(CMsgClientGetUserStatsResponse response, Logger logger) {
    List<StatData> result = [];
    KeyValue keyValues = new();
    if (response.schema != null) {
      using (MemoryStream ms = new(response.schema)) {
        if (!keyValues.TryReadAsBinary(ms)) {
          logger.Error(string.Format(CultureInfo.CurrentCulture, Strings.ErrorIsInvalid, nameof(response.schema)));
          return null;
        }
      }

      List<KeyValue> schemaStats = keyValues.Children.FirstOrDefault(child => child.Name == "stats")?.Children ?? [];
      //first we enumerate all real achievements
      foreach (KeyValue stat in schemaStats) {
        string? childTypeValue = stat.Children.FirstOrDefault(child => child.Name == "type")?.Value?.ToUpperInvariant();
        if (childTypeValue == "4" || childTypeValue == "ACHIEVEMENTS") {
          foreach (KeyValue achievement in stat.Children.FirstOrDefault(child => child.Name == "bits")?.Children ?? []) {
            if (int.TryParse(achievement.Name, out int bitNum) && (uint) bitNum < 32) {
              if (uint.TryParse(stat.Name, out uint statNum)) {
                uint? stat_value = response.stats.FirstOrDefault(statElement => statElement.stat_id == statNum)?.stat_value;
                bool isSet = stat_value != null && (stat_value & (uint) 1 << bitNum) != 0;

                bool restricted = achievement.Children.FirstOrDefault(child => child.Name == "permission" && child.Value != null) != null;

                KeyValue? progress = achievement.Children.FirstOrDefault(child => child.Name == "progress");
                string lang = "english";
                string? name = achievement.Children.FirstOrDefault(child => child.Name == "display")?.Children?.FirstOrDefault(child => child.Name == "name")?.Children?.FirstOrDefault(child => child.Name == lang)?.Value;
                string? apiName = achievement.Children.FirstOrDefault(child => child.Name == "name")?.Value;
                StatData data = new() {
                  StatNum = statNum,
                  BitNum = bitNum,
                  IsSet = isSet,
                  Restricted = restricted,
                  DependancyName = string.Empty,
                  Name = name,
                  StatValue = stat_value ?? 0,
                  APIName = apiName ?? string.Empty,
                };
                if (progress != null && !TryResolveDependency(data, progress, schemaStats, response, out string? failureReason)) {
                  data.HasUnsupportedProgress = true;
                  logger.Warning($"App {response.game_id}, achievement {data.APIName}: unsupported progress dependency '{data.DependancyName ?? "<missing>"}', operation '{progress["value"]["operation"].Value ?? "<missing>"}', max_val '{progress["max_val"].Value ?? "<missing>"}': {failureReason}.");
                }
                result.Add(data);

              }
            }
          }
        }
      }
    }
    else {
      return null;
    }
    return result;
  }

  private static bool TryResolveDependency(StatData data, KeyValue progress, List<KeyValue> schemaStats, CMsgClientGetUserStatsResponse response, out string? failureReason) {
    failureReason = null;
    KeyValue expression = progress["value"];
    data.DependancyName = expression["operand1"].Value;
    if (string.IsNullOrEmpty(data.DependancyName)) {
      failureReason = "missing progress value.operand1";
      return false;
    }

    KeyValue? dependency = null;
    foreach (KeyValue statDefinition in schemaStats) {
      if (!string.Equals(statDefinition["name"].Value, data.DependancyName, StringComparison.Ordinal)) {
        continue;
      }

      if (dependency != null) {
        failureReason = "multiple schema stats have the dependency name";
        return false;
      }

      dependency = statDefinition;
    }

    if (dependency == null) {
      failureReason = "dependency stat was not found in the schema";
      return false;
    }

    if (!uint.TryParse(dependency.Name, out uint statId)) {
      failureReason = $"invalid dependency stat ID '{dependency.Name}'";
      return false;
    }

    if (statId == data.StatNum) {
      failureReason = $"dependency references the achievement bitfield stat {statId}";
      return false;
    }

    data.Dependancy = statId;
    data.Restricted |= int.TryParse(dependency["permission"].Value, out int permission) && permission > 1;

    string? operation = expression["operation"].Value;
    if (!string.IsNullOrEmpty(operation) && !operation.Equals("statvalue", StringComparison.OrdinalIgnoreCase)) {
      failureReason = "unsupported progress operation (expected statvalue)";
      return false;
    }

    string? dependencyType = dependency["type"].Value;
    if (dependencyType?.ToUpperInvariant() is not ("1" or "INT")) {
      failureReason = $"unsupported dependency type '{dependencyType ?? "<missing>"}' (expected INT/1)";
      return false;
    }

    if (!int.TryParse(progress["max_val"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out int target)) {
      failureReason = "max_val is not a valid 32-bit integer target";
      return false;
    }

    CMsgClientGetUserStatsResponse.Stats? stat = response.stats.FirstOrDefault(item => item.stat_id == statId);
    string? defaultValue = dependency["default"].Value;
    int currentValue = 0;
    if (stat != null) {
      currentValue = unchecked((int) stat.stat_value);
    }
    else if (defaultValue != null && !int.TryParse(defaultValue, NumberStyles.Float, CultureInfo.InvariantCulture, out currentValue)) {
      failureReason = $"dependency default '{defaultValue}' is not a valid 32-bit integer";
      return false;
    }

    data.DependancyValue = unchecked((uint) target);
    data.UpdateDependency = currentValue < target;
    return true;
  }

  internal static IEnumerable<CMsgClientStoreUserStats2.Stats> GetStatsToSet(List<CMsgClientStoreUserStats2.Stats> statsToSet, StatData statToSet, bool set = true) {
    if (statToSet == null || statToSet.Restricted || statToSet.HasUnsupportedProgress || (set && statToSet.IsSet) || (uint) statToSet.BitNum >= 32) {
      yield break;
    }

    CMsgClientStoreUserStats2.Stats? currentstat = statsToSet.FirstOrDefault(stat => stat.stat_id == statToSet.StatNum);
    if (currentstat == null) {
      currentstat = new CMsgClientStoreUserStats2.Stats() {
        stat_id = statToSet.StatNum,
        stat_value = statToSet.StatValue
      };
      yield return currentstat;
    }

    uint statMask = (uint) 1 << statToSet.BitNum;
    if (set) {
      currentstat.stat_value |= statMask;
    }
    else {
      currentstat.stat_value &= ~statMask;
    }

    if (set ? statToSet.UpdateDependency : !string.IsNullOrEmpty(statToSet.DependancyName)) {
      CMsgClientStoreUserStats2.Stats? dependancystat = statsToSet.FirstOrDefault(stat => stat.stat_id == statToSet.Dependancy);
      if (dependancystat == null) {
        dependancystat = new CMsgClientStoreUserStats2.Stats() {
          stat_id = statToSet.Dependancy,
          stat_value = set ? statToSet.DependancyValue : 0
        };
        yield return dependancystat;
      }
    }
  }

}
