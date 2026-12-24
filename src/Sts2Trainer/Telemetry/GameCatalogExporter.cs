using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using Sts2Trainer.Core;
using Sts2Trainer.State;

namespace Sts2Trainer.Telemetry;

/// <summary>
/// Exports the static game catalog (cards, relics, potions, powers, monsters, encounters)
/// to %APPDATA%\Sts2Trainer\game_catalog.json once per schema version for offline ML feature building.
/// </summary>
public static class GameCatalogExporter
{
    private const string CatalogSchemaVersion = "3.0.0";
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true
    };

    private static bool _exportedThisSession;

    public static string CatalogPath
    {
        get
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "Sts2Trainer", "game_catalog.json");
        }
    }

    public static void EnsureExportedOnce()
    {
        if (_exportedThisSession)
        {
            return;
        }

        _exportedThisSession = true;
        try
        {
            string path = CatalogPath;
            if (File.Exists(path))
            {
                string existing = File.ReadAllText(path, Encoding.UTF8);
                if (existing.Contains($"\"schema_version\": \"{CatalogSchemaVersion}\"", StringComparison.Ordinal))
                {
                    return;
                }
            }

            var cards = new List<object>();
            foreach (CardModel card in ModelDb.AllCards)
            {
                CardSnapshot snap = StateReader.ToCardSnapshot(card);
                var vars = new Dictionary<string, decimal>();
                try
                {
                    foreach (KeyValuePair<string, DynamicVar> kv in card.DynamicVars)
                    {
                        vars[kv.Key] = kv.Value.BaseValue;
                    }
                }
                catch
                {
                    // Skip dynamic var dump if card requires live combat state
                }

                cards.Add(new
                {
                    id = snap.Id,
                    title = snap.Title,
                    type = snap.Category.ToString(),
                    rarity = card.Rarity.ToString(),
                    cost = snap.Cost,
                    costs_x = snap.CostsX,
                    star_cost = snap.StarCost,
                    target_type = card.TargetType.ToString(),
                    roles = snap.Roles.ToString(),
                    role_tags = snap.FormatShortRoleTags(),
                    dynamics = snap.Dynamics.ToString(),
                    draw_amount = snap.DrawAmount,
                    leaves_cycle = snap.LeavesCycleAfterFirstPlay,
                    description_text = snap.DescriptionText,
                    dynamic_vars = vars
                });
            }

            var relics = ModelDb.AllRelics.Select(r => new
            {
                id = r.Id.Entry,
                title = SafeTitle(() => r.Title.GetFormattedText(), r.Id.Entry),
                rarity = r.Rarity.ToString()
            }).ToList();

            var potions = ModelDb.AllPotions.Select(p => new
            {
                id = p.Id.Entry,
                title = SafeTitle(() => p.Title.GetFormattedText(), p.Id.Entry),
                rarity = p.Rarity.ToString()
            }).ToList();

            var powers = ModelDb.AllPowers.Select(pw => new
            {
                id = pw.Id.Entry,
                power_type = pw.Type.ToString()
            }).ToList();

            var monsters = ModelDb.Monsters.Select(m => new
            {
                id = m.Id.Entry,
                title = SafeTitle(() => m.Title.GetFormattedText(), m.Id.Entry)
            }).ToList();

            var encounters = ModelDb.AllEncounters.Select(e => new
            {
                id = e.Id.Entry,
                room_type = e.RoomType.ToString()
            }).ToList();

            var payload = new
            {
                schema_version = CatalogSchemaVersion,
                exported_at = DateTimeOffset.Now.ToString("O"),
                counts = new
                {
                    cards = cards.Count,
                    relics = relics.Count,
                    potions = potions.Count,
                    powers = powers.Count,
                    monsters = monsters.Count,
                    encounters = encounters.Count
                },
                cards,
                relics,
                potions,
                powers,
                monsters,
                encounters
            };

            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, JsonSerializer.Serialize(payload, JsonOptions), Utf8NoBom);
            Log.Info($"[Sts2Trainer] Exported game_catalog.json ({cards.Count} cards, {relics.Count} relics, {monsters.Count} monsters).");
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] Game catalog export skipped/failed: {ex.Message}");
        }
    }

    private static string SafeTitle(Func<string> getter, string fallback)
    {
        try
        {
            string val = getter();
            return string.IsNullOrWhiteSpace(val) ? fallback : val;
        }
        catch
        {
            return fallback;
        }
    }
}
