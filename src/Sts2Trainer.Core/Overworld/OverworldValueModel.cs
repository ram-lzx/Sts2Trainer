using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sts2Trainer.Core.Overworld;

public sealed record OverworldFeatureState(
    int ActIndex,
    int Floor,
    int PlayerHp,
    int PlayerMaxHp,
    int Gold,
    int MaxEnergy,
    IReadOnlyList<CardSnapshot> Deck,
    IReadOnlyList<string>? RelicIds = null,
    string? ActBossId = null,
    string? CharacterId = null);

public sealed class MlpFoldArtifact
{
    [JsonPropertyName("scaler_mean")]
    public float[]? ScalerMean { get; set; }

    [JsonPropertyName("scaler_std")]
    public float[]? ScalerStd { get; set; }

    [JsonPropertyName("W1")]
    public float[][]? W1 { get; set; }

    [JsonPropertyName("b1")]
    public float[]? B1 { get; set; }

    [JsonPropertyName("W2")]
    public float[][]? W2 { get; set; }

    [JsonPropertyName("b2")]
    public float[]? B2 { get; set; }

    [JsonPropertyName("W3")]
    public float[][]? W3 { get; set; }

    [JsonPropertyName("b3")]
    public float[]? B3 { get; set; }

    [JsonPropertyName("W_skip")]
    public float[][]? WSkip { get; set; }
}

public sealed class OverworldValueArtifact
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = "";

    [JsonPropertyName("character")]
    public string Character { get; set; } = "IRONCLAD";

    [JsonPropertyName("synergy_schema")]
    public string SynergySchema { get; set; } = "ironclad_v1";

    [JsonPropertyName("base_max_hp")]
    public float BaseMaxHp { get; set; } = 80.0f;

    [JsonPropertyName("ascension")]
    public int Ascension { get; set; } = 10;

    [JsonPropertyName("num_runs")]
    public int NumRuns { get; set; }

    [JsonPropertyName("num_steps")]
    public int NumSteps { get; set; }

    [JsonPropertyName("macro_count")]
    public int MacroCount { get; set; } = 13;

    [JsonPropertyName("synergy_count")]
    public int SynergyCount { get; set; } = 8;

    [JsonPropertyName("scaled_count")]
    public int ScaledCount { get; set; } = 21;

    [JsonPropertyName("latest_regime")]
    public string LatestRegime { get; set; } = "";

    [JsonPropertyName("blend_lr_weight")]
    public double BlendLrWeight { get; set; } = 1.0;

    [JsonPropertyName("synergy_sets")]
    public Dictionary<string, string[]>? SynergySets { get; set; }

    [JsonPropertyName("feature_names")]
    public string[] FeatureNames { get; set; } = Array.Empty<string>();

    [JsonPropertyName("feature_run_counts")]
    public int[]? FeatureRunCounts { get; set; }

    [JsonPropertyName("scaler_mean")]
    public float[] ScalerMean { get; set; } = Array.Empty<float>();

    [JsonPropertyName("scaler_std")]
    public float[] ScalerStd { get; set; } = Array.Empty<float>();

    [JsonPropertyName("linear_weights")]
    public float[] LinearWeights { get; set; } = Array.Empty<float>();

    [JsonPropertyName("linear_bias")]
    public float LinearBias { get; set; }

    [JsonPropertyName("mlp_folds")]
    public List<MlpFoldArtifact>? MlpFolds { get; set; }
}

/// <summary>
/// Pure-C# zero-dependency hot-loaded step-level Overworld Value Model V_theta(s_t).
/// Strictly dormant (Active == null, all residuals 0) when no champion file exists or
/// STS2TRAINER_ML_MODEL is set to NONE / OFF / 0.
/// </summary>
public sealed class OverworldValueModel
{
    public const double DefaultAlpha = 160.0;
    public const int MaxDraftOrRelicDelta = 22;
    public const int MaxRemovalDelta = 18;
    private const double ShrinkagePriorRuns = 30.0;

    private static readonly object Sync = new();
    private static bool _initialized;
    private static OverworldValueModel? _envModel;
    private static string _envModelTag = "NONE";
    private static double _envAlpha = DefaultAlpha;

    private static bool _hasTestOverride;
    private static OverworldValueModel? _testModel;
    private static double? _testAlphaOverride;

    private sealed class CompiledMlpFold
    {
        public int InputDim;
        public int H1;
        public int H2;
        public float[]? ScalerMean;
        public float[]? ScalerStd;
        public float[] W1Flat = Array.Empty<float>(); // [InputDim * H1]
        public float[] B1 = Array.Empty<float>();
        public float[] W2Flat = Array.Empty<float>(); // [H1 * H2]
        public float[] B2 = Array.Empty<float>();
        public float[] W3 = Array.Empty<float>();     // [H2]
        public float B3;
        public float[] WSkip = Array.Empty<float>();  // [InputDim]
    }

    private readonly OverworldValueArtifact _artifact;
    private readonly string _tag;
    private readonly int _dim;
    private readonly int _scaledCount;
    private readonly int _latestRegimeIdx;
    private readonly double _blendLrWeight;

    private readonly Dictionary<string, int> _cardIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _relicIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _bossIndex = new(StringComparer.Ordinal);
    private readonly int[] _runCounts;

    private readonly string _synergySchema;
    private readonly float _baseMaxHp;

    private readonly HashSet<string> _curseIds;
    private readonly HashSet<string> _exhaustEnablers;
    private readonly HashSet<string> _selfHpCards;
    private readonly HashSet<string> _multihitCards;
    private readonly HashSet<string> _strSources;
    private readonly HashSet<string> _healRelics;
    private readonly HashSet<string> _highCostCards;
    private readonly HashSet<string> _vulnCards;
    private readonly HashSet<string> _realAttacks;

    // Silent v1 synergy sets
    private readonly HashSet<string> _shivGenerators;
    private readonly HashSet<string> _shivScalers;
    private readonly HashSet<string> _poisonSources;
    private readonly HashSet<string> _poisonAmplifiers;
    private readonly HashSet<string> _discardEnablers;
    private readonly HashSet<string> _discardPayoffs;
    private readonly HashSet<string> _weakVulnSources;
    private readonly HashSet<string> _payoffAttacks;
    private readonly HashSet<string> _drawAndHighCostCards;
    private readonly HashSet<string> _dexSources;
    private readonly HashSet<string> _blockSkills;

    private readonly List<CompiledMlpFold> _mlpFolds = new();

    public string Tag => _tag;
    public OverworldValueArtifact Artifact => _artifact;

    public static OverworldValueModel? Active
    {
        get
        {
            if (_hasTestOverride) return _testModel;
            EnsureInitialized();
            return _envModel;
        }
    }

    public static string ActiveModelTag
    {
        get
        {
            OverworldValueModel? m = Active;
            return m == null ? "NONE" : m._tag;
        }
    }

    public static double Alpha
    {
        get
        {
            if (_hasTestOverride && _testAlphaOverride.HasValue)
            {
                return Math.Clamp(_testAlphaOverride.Value, 0.0, 400.0);
            }
            EnsureInitialized();
            return _envAlpha;
        }
    }

    private static void EnsureInitialized()
    {
        if (_initialized) return;
        lock (Sync)
        {
            if (_initialized) return;
            ReloadFromEnvironmentLocked();
            _initialized = true;
        }
    }

    public static void ReloadFromEnvironment()
    {
        lock (Sync)
        {
            ReloadFromEnvironmentLocked();
            _initialized = true;
        }
    }

    private static void ReloadFromEnvironmentLocked()
    {
        _envModel = null;
        _envModelTag = "NONE";
        _envAlpha = ReadAlphaFromEnv();

        try
        {
            string? envPath = Environment.GetEnvironmentVariable("STS2TRAINER_ML_MODEL")?.Trim();
            if (!string.IsNullOrEmpty(envPath))
            {
                if (string.Equals(envPath, "NONE", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(envPath, "OFF", StringComparison.OrdinalIgnoreCase) ||
                    envPath == "0")
                {
                    return;
                }

                if (File.Exists(envPath))
                {
                    string json = File.ReadAllText(envPath);
                    string tag = Path.GetFileName(envPath);
                    _envModel = LoadFromJson(json, tag);
                    _envModelTag = _envModel != null ? tag : "NONE";
                }
                return;
            }

            string? asmDir = null;
            try
            {
                string loc = typeof(OverworldValueModel).Assembly.Location;
                if (!string.IsNullOrEmpty(loc)) asmDir = Path.GetDirectoryName(loc);
            }
            catch { }

            if (!string.IsNullOrEmpty(asmDir))
            {
                string? benchChar = Environment.GetEnvironmentVariable("STS2TRAINER_BENCH_CHAR")?.Trim();
                OverworldValueModel? loaded = LoadAutoModelFromDirectory(asmDir, benchChar);
                if (loaded != null)
                {
                    _envModel = loaded;
                    _envModelTag = loaded._tag;
                }
            }
        }
        catch
        {
            _envModel = null;
            _envModelTag = "NONE";
        }
    }

    public static OverworldValueModel? LoadAutoModelFromDirectory(string directory, string? characterId)
    {
        if (string.IsNullOrEmpty(directory)) return null;
        string? charClean = string.IsNullOrWhiteSpace(characterId) ? null : characterId.Trim();

        if (!string.IsNullOrEmpty(charClean))
        {
            string charFile = $"overworld_value_{charClean.ToLowerInvariant()}.json";
            string charPath = Path.Combine(directory, charFile);
            if (File.Exists(charPath))
            {
                OverworldValueModel? m = LoadFromJson(File.ReadAllText(charPath), charFile);
                if (m != null && m.MatchesCharacter(charClean))
                {
                    return m;
                }
            }
        }

        string champPath = Path.Combine(directory, "overworld_value_champion.json");
        if (File.Exists(champPath))
        {
            OverworldValueModel? m = LoadFromJson(File.ReadAllText(champPath), "overworld_value_champion.json");
            if (m != null && m.MatchesCharacter(charClean))
            {
                return m;
            }
        }

        return null;
    }

    public static void SetOverrideForTesting(OverworldValueModel? model, double? alphaOverride = null)
    {
        lock (Sync)
        {
            if (model == null && !alphaOverride.HasValue)
            {
                _hasTestOverride = false;
                _testModel = null;
                _testAlphaOverride = null;
            }
            else
            {
                _hasTestOverride = true;
                _testModel = model;
                _testAlphaOverride = alphaOverride;
            }
        }
    }

    public static OverworldValueModel? LoadFromJson(string json, string tag = "in_memory")
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            OverworldValueArtifact? art = JsonSerializer.Deserialize<OverworldValueArtifact>(json);
            if (art == null || art.FeatureNames.Length == 0 || art.LinearWeights.Length != art.FeatureNames.Length)
            {
                return null;
            }
            return new OverworldValueModel(art, tag);
        }
        catch
        {
            return null;
        }
    }

    private OverworldValueModel(OverworldValueArtifact artifact, string tag)
    {
        _artifact = artifact;
        _tag = tag;
        _dim = artifact.FeatureNames.Length;
        _scaledCount = Math.Clamp(artifact.ScaledCount > 0 ? artifact.ScaledCount : (artifact.MacroCount + artifact.SynergyCount), 0, _dim);
        _blendLrWeight = Math.Clamp(artifact.BlendLrWeight, 0.0, 1.0);

        _runCounts = new int[_dim];
        if (artifact.FeatureRunCounts != null)
        {
            int copyLen = Math.Min(_dim, artifact.FeatureRunCounts.Length);
            Array.Copy(artifact.FeatureRunCounts, _runCounts, copyLen);
        }

        int regIdx = -1;
        string targetRegName = string.IsNullOrEmpty(artifact.LatestRegime) ? "" : $"regime:{artifact.LatestRegime}";
        for (int i = 0; i < _dim; i++)
        {
            string fn = artifact.FeatureNames[i];
            if (fn.StartsWith("card:", StringComparison.Ordinal))
            {
                _cardIndex[fn[5..].ToUpperInvariant()] = i;
            }
            else if (fn.StartsWith("relic:", StringComparison.Ordinal))
            {
                _relicIndex[fn[6..].ToUpperInvariant()] = i;
            }
            else if (fn.StartsWith("boss:", StringComparison.Ordinal))
            {
                _bossIndex[fn[5..].ToUpperInvariant()] = i;
            }
            else if (fn.StartsWith("regime:", StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(targetRegName) && string.Equals(fn, targetRegName, StringComparison.Ordinal))
                {
                    regIdx = i;
                }
                else if (regIdx < 0)
                {
                    regIdx = i;
                }
            }
        }
        _latestRegimeIdx = regIdx;

        _synergySchema = string.IsNullOrWhiteSpace(artifact.SynergySchema)
            ? "ironclad_v1"
            : artifact.SynergySchema.Trim().ToLowerInvariant();
        _baseMaxHp = artifact.BaseMaxHp > 0.0f ? artifact.BaseMaxHp : 80.0f;

        _curseIds = LoadSet(artifact.SynergySets, "curse_ids");
        _exhaustEnablers = LoadSet(artifact.SynergySets, "exhaust_enablers");
        _selfHpCards = LoadSet(artifact.SynergySets, "self_hp_cards");
        _multihitCards = LoadSet(artifact.SynergySets, "multihit_cards");
        _strSources = LoadSet(artifact.SynergySets, "str_sources");
        _healRelics = LoadSet(artifact.SynergySets, "heal_relics");
        _highCostCards = LoadSet(artifact.SynergySets, "high_cost_cards");
        _vulnCards = LoadSet(artifact.SynergySets, "vuln_cards");
        _realAttacks = LoadSet(artifact.SynergySets, "real_attacks");

        _shivGenerators = LoadSet(artifact.SynergySets, "shiv_generators");
        _shivScalers = LoadSet(artifact.SynergySets, "shiv_scalers");
        _poisonSources = LoadSet(artifact.SynergySets, "poison_sources");
        _poisonAmplifiers = LoadSet(artifact.SynergySets, "poison_amplifiers");
        _discardEnablers = LoadSet(artifact.SynergySets, "discard_enablers");
        _discardPayoffs = LoadSet(artifact.SynergySets, "discard_payoffs");
        _weakVulnSources = LoadSet(artifact.SynergySets, "weak_vuln_sources");
        _payoffAttacks = LoadSet(artifact.SynergySets, "payoff_attacks");
        _drawAndHighCostCards = LoadSet(artifact.SynergySets, "draw_and_highcost_cards");
        _dexSources = LoadSet(artifact.SynergySets, "dex_sources");
        _blockSkills = LoadSet(artifact.SynergySets, "block_skills");

        if (_blendLrWeight < 1.0 && artifact.MlpFolds != null)
        {
            foreach (MlpFoldArtifact fold in artifact.MlpFolds)
            {
                CompiledMlpFold? compiled = CompileFold(fold, _dim);
                if (compiled != null) _mlpFolds.Add(compiled);
            }
        }
    }

    private static CompiledMlpFold? CompileFold(MlpFoldArtifact fold, int dim)
    {
        if (fold.W1 == null || fold.B1 == null || fold.W2 == null || fold.B2 == null ||
            fold.W3 == null || fold.B3 == null || fold.WSkip == null)
        {
            return null;
        }
        if (fold.W1.Length != dim || fold.WSkip.Length != dim || fold.B3.Length == 0)
        {
            return null;
        }

        int h1 = fold.B1.Length;
        int h2 = fold.B2.Length;
        if (h1 == 0 || h2 == 0 || fold.W2.Length != h1 || fold.W3.Length != h2)
        {
            return null;
        }

        var w1Flat = new float[dim * h1];
        for (int i = 0; i < dim; i++)
        {
            float[] row = fold.W1[i];
            if (row == null || row.Length != h1) return null;
            Array.Copy(row, 0, w1Flat, i * h1, h1);
        }

        var w2Flat = new float[h1 * h2];
        for (int i = 0; i < h1; i++)
        {
            float[] row = fold.W2[i];
            if (row == null || row.Length != h2) return null;
            Array.Copy(row, 0, w2Flat, i * h2, h2);
        }

        var w3 = new float[h2];
        for (int i = 0; i < h2; i++)
        {
            float[] row = fold.W3[i];
            if (row == null || row.Length == 0) return null;
            w3[i] = row[0];
        }

        var wSkip = new float[dim];
        for (int i = 0; i < dim; i++)
        {
            float[] row = fold.WSkip[i];
            if (row == null || row.Length == 0) return null;
            wSkip[i] = row[0];
        }

        return new CompiledMlpFold
        {
            InputDim = dim,
            H1 = h1,
            H2 = h2,
            ScalerMean = fold.ScalerMean,
            ScalerStd = fold.ScalerStd,
            W1Flat = w1Flat,
            B1 = (float[])fold.B1.Clone(),
            W2Flat = w2Flat,
            B2 = (float[])fold.B2.Clone(),
            W3 = w3,
            B3 = fold.B3[0],
            WSkip = wSkip
        };
    }

    public double PredictWinProb(OverworldFeatureState state)
    {
        var raw = new float[_dim];
        FillRawFeatures(state, raw);

        // Linear head (global scaler)
        double lrLogit = _artifact.LinearBias;
        float[] gMu = _artifact.ScalerMean;
        float[] gSd = _artifact.ScalerStd;
        float[] wLr = _artifact.LinearWeights;
        for (int i = 0; i < _dim; i++)
        {
            float xVal = raw[i];
            if (i < _scaledCount && i < gMu.Length && i < gSd.Length)
            {
                float sd = Math.Abs(gSd[i]) > 1e-6f ? gSd[i] : 1.0f;
                xVal = (xVal - gMu[i]) / sd;
            }
            if (xVal != 0.0f)
            {
                lrLogit += xVal * wLr[i];
            }
        }
        double pLr = Sigmoid(lrLogit);

        if (_blendLrWeight >= 1.0 || _mlpFolds.Count == 0)
        {
            return pLr;
        }

        // MLP ensemble head (uses per-fold scaler when exported)
        double mlpSum = 0.0;
        var scaledBuf = new float[_dim];
        for (int fi = 0; fi < _mlpFolds.Count; fi++)
        {
            CompiledMlpFold fold = _mlpFolds[fi];
            float[] fMu = fold.ScalerMean != null && fold.ScalerMean.Length >= _scaledCount ? fold.ScalerMean : gMu;
            float[] fSd = fold.ScalerStd != null && fold.ScalerStd.Length >= _scaledCount ? fold.ScalerStd : gSd;
            for (int i = 0; i < _dim; i++)
            {
                float xVal = raw[i];
                if (i < _scaledCount && i < fMu.Length && i < fSd.Length)
                {
                    float sd = Math.Abs(fSd[i]) > 1e-6f ? fSd[i] : 1.0f;
                    xVal = (xVal - fMu[i]) / sd;
                }
                scaledBuf[i] = xVal;
            }
            mlpSum += ForwardMlpFold(fold, scaledBuf);
        }
        double pMlp = mlpSum / _mlpFolds.Count;
        return _blendLrWeight * pLr + (1.0 - _blendLrWeight) * pMlp;
    }

    private static double ForwardMlpFold(CompiledMlpFold fold, float[] x)
    {
        int dim = fold.InputDim;
        int h1 = fold.H1;
        int h2 = fold.H2;

        var a1 = new float[h1];
        Array.Copy(fold.B1, a1, h1);
        double skip = fold.B3;

        for (int i = 0; i < dim; i++)
        {
            float xi = x[i];
            if (xi == 0.0f) continue;
            skip += xi * fold.WSkip[i];
            int rowOff = i * h1;
            for (int j = 0; j < h1; j++)
            {
                a1[j] += xi * fold.W1Flat[rowOff + j];
            }
        }
        for (int j = 0; j < h1; j++)
        {
            a1[j] = Silu(a1[j]);
        }

        var a2 = new float[h2];
        Array.Copy(fold.B2, a2, h2);
        for (int j = 0; j < h1; j++)
        {
            float aj = a1[j];
            if (aj == 0.0f) continue;
            int rowOff = j * h2;
            for (int k = 0; k < h2; k++)
            {
                a2[k] += aj * fold.W2Flat[rowOff + k];
            }
        }

        double logit = skip;
        for (int k = 0; k < h2; k++)
        {
            logit += Silu(a2[k]) * fold.W3[k];
        }
        return Sigmoid(logit);
    }

    private void FillRawFeatures(OverworldFeatureState state, float[] dst)
    {
        IReadOnlyList<CardSnapshot> deck = state.Deck;
        IReadOnlyList<string>? relics = state.RelicIds;

        int dlen = deck.Count;
        double dDenom = Math.Max(1.0, dlen);
        double actNorm = state.ActIndex / 2.0;
        double floorNorm = state.Floor / 50.0;
        double hpRatio = Math.Clamp((double)state.PlayerHp / Math.Max(1.0, state.PlayerMaxHp), 0.0, 1.0);
        double maxHpNorm = (state.PlayerMaxHp - _baseMaxHp) / 30.0;
        double goldNorm = Math.Min(Math.Max(0.0, state.Gold), 500.0) / 200.0;
        double maxE = state.MaxEnergy;

        bool isSilentV1 = string.Equals(_synergySchema, "silent_v1", StringComparison.Ordinal);

        int upCnt = 0, strikes = 0, defends = 0, curses = 0;
        int exEnablers = 0, selfHpCards = 0, multihitCards = 0, strSources = 0;
        int highCostCards = 0, vulnCards = 0, realAttacks = 0;
        bool hasFnp = false, hasDe = false, hasRupture = false;

        int shivGen = 0, shivScl = 0, poiSrc = 0, poiAmp = 0;
        int discEnab = 0, discPay = 0, wvSrc = 0, payAtk = 0;
        int drawHc = 0, dexSrc = 0, blkSkills = 0;

        for (int i = 0; i < dlen; i++)
        {
            CardSnapshot c = deck[i];
            if (c.IsUpgraded) upCnt++;
            string bc = NormalizeBaseCardId(c.Id);
            if (bc.StartsWith("STRIKE_", StringComparison.Ordinal)) strikes++;
            if (bc.StartsWith("DEFEND_", StringComparison.Ordinal)) defends++;
            if (_curseIds.Contains(bc)) curses++;
            if (isSilentV1)
            {
                if (_shivGenerators.Contains(bc)) shivGen++;
                if (_shivScalers.Contains(bc)) shivScl++;
                if (_poisonSources.Contains(bc)) poiSrc++;
                if (_poisonAmplifiers.Contains(bc)) poiAmp++;
                if (_discardEnablers.Contains(bc)) discEnab++;
                if (_discardPayoffs.Contains(bc)) discPay++;
                if (_weakVulnSources.Contains(bc)) wvSrc++;
                if (_payoffAttacks.Contains(bc)) payAtk++;
                if (_drawAndHighCostCards.Contains(bc)) drawHc++;
                if (_dexSources.Contains(bc)) dexSrc++;
                if (_blockSkills.Contains(bc)) blkSkills++;
            }
            else
            {
                if (_exhaustEnablers.Contains(bc)) exEnablers++;
                if (bc == "FEEL_NO_PAIN") hasFnp = true;
                if (bc == "DARK_EMBRACE") hasDe = true;
                if (_selfHpCards.Contains(bc)) selfHpCards++;
                if (bc == "RUPTURE") hasRupture = true;
                if (_multihitCards.Contains(bc)) multihitCards++;
                if (_strSources.Contains(bc)) strSources++;
                if (_highCostCards.Contains(bc)) highCostCards++;
                if (_vulnCards.Contains(bc)) vulnCards++;
                if (_realAttacks.Contains(bc)) realAttacks++;
            }
            if (_cardIndex.TryGetValue(bc, out int ci))
            {
                dst[ci] += 1.0f;
            }
        }

        int healRelics = 0;
        int relicCount = 0;
        if (relics != null)
        {
            var seenRelics = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < relics.Count; i++)
            {
                string ru = (relics[i] ?? string.Empty).Trim().ToUpperInvariant();
                if (ru.Length == 0 || !seenRelics.Add(ru)) continue;
                relicCount++;
                if (_healRelics.Contains(ru)) healRelics++;
                if (isSilentV1)
                {
                    if (_shivGenerators.Contains(ru)) shivGen++;
                    if (_shivScalers.Contains(ru)) shivScl++;
                    if (_poisonSources.Contains(ru)) poiSrc++;
                    if (_poisonAmplifiers.Contains(ru)) poiAmp++;
                    if (_discardEnablers.Contains(ru)) discEnab++;
                    if (_discardPayoffs.Contains(ru)) discPay++;
                    if (_weakVulnSources.Contains(ru)) wvSrc++;
                    if (_dexSources.Contains(ru)) dexSrc++;
                }
                else
                {
                    if (_strSources.Contains(ru)) strSources++;
                }
                if (_relicIndex.TryGetValue(ru, out int ri))
                {
                    dst[ri] = 1.0f;
                }
            }
        }

        // 13 macro features (indices 0..12)
        if (_dim > 12)
        {
            dst[0] = (float)actNorm;
            dst[1] = (float)floorNorm;
            dst[2] = (float)hpRatio;
            dst[3] = (float)maxHpNorm;
            dst[4] = (float)goldNorm;
            dst[5] = dlen;
            dst[6] = upCnt;
            dst[7] = (float)(upCnt / dDenom);
            dst[8] = strikes;
            dst[9] = defends;
            dst[10] = curses;
            dst[11] = relicCount;
            dst[12] = (float)maxE;
        }

        // 8 explicit synergy cross-features (indices 13..20)
        if (_dim > 20)
        {
            if (isSilentV1)
            {
                dst[13] = Math.Min(shivGen, 6) * Math.Min(shivScl, 4);
                dst[14] = Math.Min(poiSrc, 6) * Math.Min(poiAmp, 4);
                dst[15] = Math.Min(discEnab, 6) * Math.Min(discPay, 4);
                dst[16] = Math.Min(wvSrc, 5) * Math.Min(payAtk, 6);
                dst[17] = (float)(hpRatio * Math.Min(healRelics, 4));
                dst[18] = (float)(floorNorm * (15.0 / Math.Max(10.0, dlen)));
                dst[19] = (float)(Math.Max(0.0, maxE - 3.0) * Math.Min(drawHc, 6));
                dst[20] = Math.Min(dexSrc, 4) * Math.Min(blkSkills, 8);
            }
            else
            {
                dst[13] = Math.Min(exEnablers, 6) * (hasFnp ? 1.0f : 0.0f);
                dst[14] = Math.Min(exEnablers, 6) * (hasDe ? 1.0f : 0.0f);
                dst[15] = Math.Min(selfHpCards, 5) * (hasRupture ? 1.0f : 0.0f);
                dst[16] = Math.Min(multihitCards, 6) * Math.Min(strSources, 4);
                dst[17] = (float)(hpRatio * Math.Min(healRelics, 4));
                dst[18] = (float)(floorNorm * (15.0 / Math.Max(10.0, dlen)));
                dst[19] = (float)(Math.Max(0.0, maxE - 3.0) * Math.Min(highCostCards, 6));
                dst[20] = Math.Min(vulnCards, 4) * Math.Min(realAttacks, 8);
            }
        }

        if (!string.IsNullOrEmpty(state.ActBossId))
        {
            string bid = state.ActBossId.Trim().ToUpperInvariant();
            if (_bossIndex.TryGetValue(bid, out int bi))
            {
                dst[bi] = 1.0f;
            }
        }

        if (_latestRegimeIdx >= 0)
        {
            dst[_latestRegimeIdx] = 1.0f;
        }
    }

    public bool MatchesCharacter(string? characterId = null)
    {
        string? targetChar = !string.IsNullOrWhiteSpace(characterId)
            ? characterId.Trim()
            : Environment.GetEnvironmentVariable("STS2TRAINER_BENCH_CHAR")?.Trim();
        if (string.IsNullOrEmpty(targetChar) || string.IsNullOrWhiteSpace(_artifact.Character))
        {
            return true;
        }
        return string.Equals(targetChar, _artifact.Character.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public int ComputeDraftCardDeltaScore(OverworldFeatureState baseState, CardSnapshot candidate, string? characterId = null)
    {
        if (!MatchesCharacter(characterId ?? baseState.CharacterId)) return 0;
        string bc = NormalizeBaseCardId(candidate.Id);
        if (!_cardIndex.TryGetValue(bc, out int ci)) return 0;
        int runCount = _runCounts[ci];
        if (runCount <= 0) return 0;

        var afterDeck = new List<CardSnapshot>(baseState.Deck.Count + 1);
        afterDeck.AddRange(baseState.Deck);
        afterDeck.Add(candidate);

        double dp = PredictWinProb(baseState with { Deck = afterDeck }) - PredictWinProb(baseState);
        double scaled = dp * Alpha * Shrink(runCount);
        return Math.Clamp((int)Math.Round(scaled), -MaxDraftOrRelicDelta, MaxDraftOrRelicDelta);
    }

    public int ComputeRelicDeltaScore(OverworldFeatureState baseState, string relicId, string? characterId = null)
    {
        if (!MatchesCharacter(characterId ?? baseState.CharacterId)) return 0;
        string ru = (relicId ?? string.Empty).Trim().ToUpperInvariant();
        if (ru.Length == 0 || !_relicIndex.TryGetValue(ru, out int ri)) return 0;
        int runCount = _runCounts[ri];
        if (runCount <= 0) return 0;

        if (baseState.RelicIds != null &&
            baseState.RelicIds.Any(r => string.Equals(r, ru, StringComparison.OrdinalIgnoreCase)))
        {
            return 0;
        }

        var afterRelics = new List<string>((baseState.RelicIds?.Count ?? 0) + 1);
        if (baseState.RelicIds != null) afterRelics.AddRange(baseState.RelicIds);
        afterRelics.Add(ru);

        double dp = PredictWinProb(baseState with { RelicIds = afterRelics }) - PredictWinProb(baseState);
        double scaled = dp * Alpha * Shrink(runCount);
        return Math.Clamp((int)Math.Round(scaled), -MaxDraftOrRelicDelta, MaxDraftOrRelicDelta);
    }

    public int ComputeCardRemovalDeltaScore(OverworldFeatureState baseState, CardSnapshot cardToRemove, int goldCost, string? characterId = null)
    {
        if (!MatchesCharacter(characterId ?? baseState.CharacterId)) return 0;
        string bc = NormalizeBaseCardId(cardToRemove.Id);
        if (!_cardIndex.TryGetValue(bc, out int ci)) return 0;
        int runCount = _runCounts[ci];
        if (runCount <= 0) return 0;

        var afterDeck = new List<CardSnapshot>(baseState.Deck);
        int rmIdx = afterDeck.FindIndex(c =>
            string.Equals(NormalizeBaseCardId(c.Id), bc, StringComparison.Ordinal) &&
            c.IsUpgraded == cardToRemove.IsUpgraded);
        if (rmIdx < 0)
        {
            rmIdx = afterDeck.FindIndex(c => string.Equals(NormalizeBaseCardId(c.Id), bc, StringComparison.Ordinal));
        }
        if (rmIdx < 0) return 0;
        afterDeck.RemoveAt(rmIdx);

        OverworldFeatureState afterState = baseState with
        {
            Deck = afterDeck,
            Gold = Math.Max(0, baseState.Gold - Math.Max(0, goldCost))
        };
        double dp = PredictWinProb(afterState) - PredictWinProb(baseState);
        double scaled = dp * Alpha * Shrink(runCount);
        return Math.Clamp((int)Math.Round(scaled), -MaxRemovalDelta, MaxRemovalDelta);
    }

    private static string NormalizeBaseCardId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return string.Empty;
        return id.Trim().TrimEnd('+').ToUpperInvariant();
    }

    private static double Shrink(int runCount) =>
        runCount <= 0 ? 0.0 : runCount / (runCount + ShrinkagePriorRuns);

    private static double Sigmoid(double z)
    {
        if (z >= 30.0) return 1.0 / (1.0 + Math.Exp(-30.0));
        if (z <= -30.0) return 1.0 / (1.0 + Math.Exp(30.0));
        return 1.0 / (1.0 + Math.Exp(-z));
    }

    private static float Silu(float x)
    {
        double clamped = Math.Clamp(x, -30.0, 30.0);
        return (float)(x / (1.0 + Math.Exp(-clamped)));
    }

    private static HashSet<string> LoadSet(Dictionary<string, string[]>? dict, string key)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (dict != null && dict.TryGetValue(key, out string[]? arr) && arr != null)
        {
            foreach (string s in arr)
            {
                if (!string.IsNullOrWhiteSpace(s)) set.Add(s.Trim().ToUpperInvariant());
            }
        }
        return set;
    }

    private static double ReadAlphaFromEnv()
    {
        string? raw = Environment.GetEnvironmentVariable("STS2TRAINER_ML_ALPHA")?.Trim();
        if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsed))
        {
            return Math.Clamp(parsed, 0.0, 400.0);
        }
        return DefaultAlpha;
    }
}
