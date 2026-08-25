using TnTRFMod.Config;

namespace TnTRFMod.DGLab;

/// <summary>
/// DG-Lab 模组的配置项。通过主模组的配置系统注册，
/// 与主模组共用同一个 config.toml，供设置界面与脉冲逻辑读取。
/// </summary>
public static class DGLabConfig
{
    /// <summary>是否启用 DG-Lab 电击功能。</summary>
    public static ConfigEntry<bool> Enable { get; private set; } = ConfigEntry<bool>.Noop;

    /// <summary>DG-LAB 4 V4 中继服务器 WebSocket 地址。</summary>
    public static ConfigEntry<string> RelayServerUrl { get; private set; } = ConfigEntry<string>.Noop;

    /// <summary>输出通道 (A 或 B)。</summary>
    public static ConfigEntry<string> Channel { get; private set; } = ConfigEntry<string>.Noop;

    /// <summary>良 (Ryo) 判定的电击强度 (0~200)。</summary>
    public static ConfigEntry<int> RyoStrength { get; private set; } = ConfigEntry<int>.Noop;

    /// <summary>可 (Ka) 判定的电击强度 (0~200)。</summary>
    public static ConfigEntry<int> KaStrength { get; private set; } = ConfigEntry<int>.Noop;

    /// <summary>不可 (Fuka) 判定的电击强度 (0~200)。</summary>
    public static ConfigEntry<int> FukaStrength { get; private set; } = ConfigEntry<int>.Noop;

    /// <summary>漏击 (Drop) 的电击强度 (0~200)。</summary>
    public static ConfigEntry<int> DropStrength { get; private set; } = ConfigEntry<int>.Noop;

    /// <summary>电击脉冲持续时间 (毫秒)。</summary>
    public static ConfigEntry<int> PulseDurationMs { get; private set; } = ConfigEntry<int>.Noop;

    /// <summary>电击波形频率 (10~1000，内部会换算为协议值 10~240)。</summary>
    public static ConfigEntry<int> WaveFrequency { get; private set; } = ConfigEntry<int>.Noop;

    /// <summary>电击波形强度 (0~100)。</summary>
    public static ConfigEntry<int> WaveIntensity { get; private set; } = ConfigEntry<int>.Noop;

    /// <summary>注册所有配置项，应在插件 Load 时调用一次。</summary>
    public static void Register()
    {
        Enable = ConfigEntry.Register("DGLab", "Enable", "config.DGLab.Enable", true);
        RelayServerUrl = ConfigEntry.Register("DGLab", "RelayServerUrl", "config.DGLab.RelayServerUrl",
            "wss://trex.dungeon-lab.cn/v4");
        Channel = ConfigEntry.Register("DGLab", "Channel", "config.DGLab.Channel", "A");
        RyoStrength = ConfigEntry.Register("DGLab", "RyoStrength", "config.DGLab.RyoStrength", 100);
        KaStrength = ConfigEntry.Register("DGLab", "KaStrength", "config.DGLab.KaStrength", 70);
        FukaStrength = ConfigEntry.Register("DGLab", "FukaStrength", "config.DGLab.FukaStrength", 40);
        DropStrength = ConfigEntry.Register("DGLab", "DropStrength", "config.DGLab.DropStrength", 120);
        PulseDurationMs = ConfigEntry.Register("DGLab", "PulseDurationMs", "config.DGLab.PulseDurationMs", 150);
        WaveFrequency = ConfigEntry.Register("DGLab", "WaveFrequency", "config.DGLab.WaveFrequency", 100);
        WaveIntensity = ConfigEntry.Register("DGLab", "WaveIntensity", "config.DGLab.WaveIntensity", 80);
    }
}
