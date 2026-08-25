#nullable enable
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using TnTRFMod.DGLab.Coyote;
using TnTRFMod.DGLab.Relay;
using TnTRFMod.DGLab.Ui;
using TnTRFMod.Patches;
using TnTRFMod.Utils;

namespace TnTRFMod.DGLab;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
[BepInDependency(TnTrfMod.MOD_GUID)]
public class TnTRFModDGLab : BasePlugin
{
    internal static new ManualLogSource Log = null!;

    /// <summary>插件单例，供设置界面等访问。</summary>
    public static TnTRFModDGLab? Instance { get; private set; }

    /// <summary>DG-LAB 4 V4 中继客户端。</summary>
    public DGLabRelayClient Relay { get; private set; } = null!;

    /// <summary>当前设备电量 (0~100)，未读取时为 -1。</summary>
    public int BatteryLevel { get; private set; } = -1;

    /// <summary>当前选中的设备 slotId。</summary>
    public string? SlotId { get; private set; }

    private bool _waveformApplied;

    public override void Load()
    {
        Instance = this;
        Log = base.Log;
        Log.LogInfo($"Plugin {MyPluginInfo.PLUGIN_GUID} is loaded!");

        Relay = new DGLabRelayClient(Log);
        Relay.TargetIdChanged += OnTargetIdChanged;
        Relay.ClientAttached += OnClientAttached;
        Relay.ClientDisconnected += OnClientDisconnected;
        Relay.DevicesChanged += OnDevicesChanged;

        // 先合并本模组的语言资源，再注册配置项，保证配置描述能被正确解析。
        I18n.LoadMixin(LoadLocales());

        DGLabConfig.Register();
        DGLabSettingsUi.Register();
        EnsoGameBasePatch.OnSimpleHitEvent += OnSimpleHit;
    }

    /// <summary>读取本模组嵌入的语言资源文本。</summary>
    private static string LoadLocales()
    {
        var stream = typeof(TnTRFModDGLab).Assembly.GetManifestResourceStream("TnTRFMod.DGLab.Locales.toml");
        if (stream == null) return "";
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>连接中继服务器（APP 通过返回的 targetId 接入）。</summary>
    public async Task<bool> ConnectAsync()
    {
        var ok = await Relay.ConnectAsync(DGLabConfig.RelayServerUrl.Value);
        NotifyUiChanged();
        return ok;
    }

    /// <summary>断开中继连接。</summary>
    public void Disconnect()
    {
        Relay.Disconnect();
        BatteryLevel = -1;
        SlotId = null;
        _waveformApplied = false;
        NotifyUiChanged();
    }

    /// <summary>向当前通道发送一次测试脉冲（强度取“漏击”强度）。</summary>
    public void SendTestPulse()
    {
        TriggerPulse(Math.Clamp(DGLabConfig.DropStrength.Value, 0, 200));
    }

    /// <summary>将当前配置的波形应用到设备。</summary>
    public void ApplyWaveformToDevice()
    {
        _waveformApplied = false;
        var slotId = SlotId;
        if (slotId == null) return;
        ApplyWaveform(slotId);
    }

    private int GetChannel() => DGLabConfig.Channel.Value == "B" ? 1 : 0;

    private bool CanPulse()
    {
        return DGLabConfig.Enable.Value &&
               Relay.PairedClientId != null &&
               SlotId != null;
    }

    private void TriggerPulse(int strength)
    {
        if (!CanPulse() || strength <= 0) return;
        var clientId = Relay.PairedClientId;
        var slotId = SlotId;
        if (clientId == null || slotId == null) return;

        _ = Relay.SetTempIntensityAsync(clientId, slotId, GetChannel(), strength, DGLabConfig.PulseDurationMs.Value);
    }

    private void ApplyWaveform(string slotId)
    {
        var clientId = Relay.PairedClientId;
        if (clientId == null) return;

        var frequency = WaveformConverter.ConvertFrequency(DGLabConfig.WaveFrequency.Value);
        var intensity = Math.Clamp(DGLabConfig.WaveIntensity.Value, 0, 100);
        var frame = WaveformConverter.BuildFrame(frequency, intensity);

        _ = Relay.SendPulseAsync(clientId, slotId, GetChannel(), new[] { frame }, 0);
        _waveformApplied = true;
    }

    private void OnSimpleHit(int playerNum, TaikoCoreTypes.HitResultTypes hitResult, float onpuJustTime)
    {
        if (!CanPulse()) return;
        if (playerNum != 0) return;

        var strength = hitResult switch
        {
            TaikoCoreTypes.HitResultTypes.Ryo => DGLabConfig.RyoStrength.Value,
            TaikoCoreTypes.HitResultTypes.Ka => DGLabConfig.KaStrength.Value,
            TaikoCoreTypes.HitResultTypes.Fuka => DGLabConfig.FukaStrength.Value,
            TaikoCoreTypes.HitResultTypes.Drop => DGLabConfig.DropStrength.Value,
            _ => -1
        };
        if (strength <= 0) return;

        TriggerPulse(Math.Clamp(strength, 0, 200));
    }

    private void OnTargetIdChanged(object? sender, string targetId)
    {
        NotifyUiChanged();
    }

    private void OnClientAttached(object? sender, string clientId)
    {
        _waveformApplied = false;
        NotifyUiChanged();
    }

    private void OnClientDisconnected(object? sender, EventArgs e)
    {
        SlotId = null;
        BatteryLevel = -1;
        _waveformApplied = false;
        NotifyUiChanged();
    }

    private void OnDevicesChanged(object? sender, EventArgs e)
    {
        var devices = Relay.GetDevicesSnapshot();
        var device = devices.Count > 0 ? devices[0] : null;
        if (device != null)
        {
            if (SlotId != device.SlotId)
            {
                SlotId = device.SlotId;
                _waveformApplied = false;
            }

            BatteryLevel = device.Power;
            if (!_waveformApplied)
                ApplyWaveform(device.SlotId);
        }
        else
        {
            SlotId = null;
            BatteryLevel = -1;
            _waveformApplied = false;
        }

        NotifyUiChanged();
    }

    /// <summary>将 UI 刷新调度到主线程执行。</summary>
    private void NotifyUiChanged()
    {
        var instance = TnTrfMod.Instance;
        if (instance == null) return;
        instance.RunOnMainThread.Enqueue(DGLabSettingsUi.Refresh);
    }
}
