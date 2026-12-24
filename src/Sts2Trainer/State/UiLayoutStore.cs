using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using MegaCrit.Sts2.Core.Logging;

namespace Sts2Trainer.State;

public sealed class PanelLayoutState
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }
    public bool IsExpanded { get; set; }
}

/// <summary>
/// Persists user-dragged window positions, resized dimensions, and collapse states
/// to %APPDATA%\Sts2Trainer\ui_layout.json.
/// </summary>
public sealed class UiLayoutStore
{
    public static UiLayoutStore Instance { get; } = new();

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private readonly object _sync = new();
    private readonly string _path;
    private Dictionary<string, PanelLayoutState>? _cache;

    private UiLayoutStore()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _path = Path.Combine(appData, "Sts2Trainer", "ui_layout.json");
    }

    public PanelLayoutState GetOrDefault(string panelKey, PanelLayoutState fallback)
    {
        lock (_sync)
        {
            EnsureLoadedUnlocked();
            if (_cache != null && _cache.TryGetValue(panelKey, out PanelLayoutState? saved))
            {
                return new PanelLayoutState
                {
                    X = saved.X,
                    Y = saved.Y,
                    Width = Math.Max(260f, saved.Width),
                    Height = Math.Max(120f, saved.Height),
                    IsExpanded = saved.IsExpanded
                };
            }

            return fallback;
        }
    }

    public void Save(string panelKey, PanelLayoutState state)
    {
        lock (_sync)
        {
            EnsureLoadedUnlocked();
            _cache ??= new Dictionary<string, PanelLayoutState>();
            _cache[panelKey] = new PanelLayoutState
            {
                X = state.X,
                Y = state.Y,
                Width = state.Width,
                Height = state.Height,
                IsExpanded = state.IsExpanded
            };

            try
            {
                string? dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(_cache, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_path, json, Utf8NoBom);
            }
            catch (Exception ex)
            {
                Log.Warn($"[Sts2Trainer] Failed to save ui_layout.json: {ex.Message}");
            }
        }
    }

    private void EnsureLoadedUnlocked()
    {
        if (_cache != null) return;
        _cache = new Dictionary<string, PanelLayoutState>();
        try
        {
            if (!File.Exists(_path)) return;
            string json = File.ReadAllText(_path, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, PanelLayoutState>>(json);
            if (parsed != null)
            {
                _cache = parsed;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] Failed to load ui_layout.json: {ex.Message}");
        }
    }
}
