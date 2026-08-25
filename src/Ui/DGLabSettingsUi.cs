#nullable enable
using System;
using System.Globalization;
using System.Threading.Tasks;
using TnTRFMod.DGLab.Relay;
using TnTRFMod.Ui;
using TnTRFMod.Ui.Widgets;
using TnTRFMod.Utils;
using UnityEngine;

namespace TnTRFMod.DGLab.Ui;

/// <summary>
/// DG-Lab 中继配置工具：在模组设置界面 (F8) 中注册一个标签页，
/// 用于连接中继服务器、显示配对信息，并调整不同击打结果对应的电击脉冲参数。
/// </summary>
public static class DGLabSettingsUi
{
    private static bool _built;
    private static ScrollContainerUi? _container;
    private static TextUi? _status;
    private static TextUi? _battery;
    private static TextUi? _target;
    private static ButtonUi? _enableButton;
    private static TextFieldUi? _relayUrl;
    private static SelectUi<string>? _channel;
    private static TextFieldUi? _ryo;
    private static TextFieldUi? _ka;
    private static TextFieldUi? _fuka;
    private static TextFieldUi? _drop;
    private static TextFieldUi? _duration;
    private static TextFieldUi? _waveFreq;
    private static TextFieldUi? _waveIntensity;

    private static readonly Color ActiveColor = new(0.16f, 0.55f, 0.32f, 1f);
    private static readonly Color InactiveColor = new(0.24f, 0.27f, 0.34f, 1f);
    private static readonly Color RowColor = new(0.105f, 0.12f, 0.16f, 0.98f);

    public static void Register()
    {
        ModSettingsScreenUi.RegisterPage(new ModSettingsScreenUi.ModSettingsPage
        {
            Id = "dglab",
            Title = "DG-Lab 电击",
            Build = Build,
            Refresh = Refresh,
            Hide = Hide
        });
    }

    private static void Build(FrameUi root)
    {
        if (_built) return;
        _built = true;

        _container = new ScrollContainerUi
        {
            Size = new Vector2(650f, 770f),
            Color = new Color(0.035f, 0.04f, 0.06f, 0.96f)
        };
        root.AddChild(_container);
        _container.Position = Vector2.zero;

        _status = new TextUi { Text = "未连接", FontSize = 20f, Color = Color.white, Size = new Vector2(650f, 34f) };
        _container.AddChild(_status);

        _battery = new TextUi { Text = "", FontSize = 18f, Color = new Color(0.72f, 0.78f, 0.86f), Size = new Vector2(650f, 28f) };
        _container.AddChild(_battery);

        _target = new TextUi { Text = "", FontSize = 16f, Color = new Color(0.6f, 0.85f, 0.95f), Size = new Vector2(650f, 56f), WordWrap = true };
        _container.AddChild(_target);

        _enableButton = new ButtonUi { Text = "已启用", Size = new Vector2(220f, 48f), ButtonColor = ActiveColor };
        _container.AddChild(_enableButton);
        _enableButton.AddListener((Action)ToggleEnable);

        var connect = new ButtonUi { Text = "连接中继服务器", Size = new Vector2(220f, 48f), ButtonColor = ActiveColor };
        _container.AddChild(connect);
        connect.AddListener((Action)Connect);

        var disconnect = new ButtonUi { Text = "断开连接", Size = new Vector2(220f, 48f), ButtonColor = InactiveColor };
        _container.AddChild(disconnect);
        disconnect.AddListener((Action)Disconnect);

        _relayUrl = AddStringRow(_container, "中继服务器地址", DGLabConfig.RelayServerUrl.Value,
            value => DGLabConfig.RelayServerUrl.Value = value.Trim());

        _channel = new SelectUi<string>(DGLabConfig.Channel.Value)
        {
            Size = new Vector2(220f, 48f),
            Items = new[]
            {
                new SelectUi<string>.SelectItem
                {
                    Value = "A",
                    Text = new I18n.I18nResult(DataConst.LanguageType.ChineseS, "A", "A 通道")
                },
                new SelectUi<string>.SelectItem
                {
                    Value = "B",
                    Text = new I18n.I18nResult(DataConst.LanguageType.ChineseS, "B", "B 通道")
                }
            }
        };
        _container.AddChild(_channel);
        _channel.AddOnValueChangedListener(OnChannelChanged);

        _ryo = AddIntRow(_container, "良 (Ryo) 电击强度", () => DGLabConfig.RyoStrength.Value,
            value => DGLabConfig.RyoStrength.Value = value, 0, 200);
        _ka = AddIntRow(_container, "可 (Ka) 电击强度", () => DGLabConfig.KaStrength.Value,
            value => DGLabConfig.KaStrength.Value = value, 0, 200);
        _fuka = AddIntRow(_container, "不可 (Fuka) 电击强度", () => DGLabConfig.FukaStrength.Value,
            value => DGLabConfig.FukaStrength.Value = value, 0, 200);
        _drop = AddIntRow(_container, "漏击 (Drop) 电击强度", () => DGLabConfig.DropStrength.Value,
            value => DGLabConfig.DropStrength.Value = value, 0, 200);
        _duration = AddIntRow(_container, "脉冲持续时间 (毫秒)", () => DGLabConfig.PulseDurationMs.Value,
            value => DGLabConfig.PulseDurationMs.Value = value, 0, 5000);
        _waveFreq = AddIntRow(_container, "波形频率 (10~1000)", () => DGLabConfig.WaveFrequency.Value,
            value => DGLabConfig.WaveFrequency.Value = value, 10, 1000);
        _waveIntensity = AddIntRow(_container, "波形强度 (0~100)", () => DGLabConfig.WaveIntensity.Value,
            value => DGLabConfig.WaveIntensity.Value = value, 0, 100);

        var test = new ButtonUi { Text = "发送测试脉冲", Size = new Vector2(220f, 48f), ButtonColor = ActiveColor };
        _container.AddChild(test);
        test.AddListener((Action)TestPulse);

        Refresh();
    }

    public static void Refresh()
    {
        if (_container == null) return;

        var plugin = TnTRFModDGLab.Instance;
        var state = plugin?.Relay?.State ?? DGLabConnectionState.Disconnected;
        if (_status != null)
        {
            _status.Text = state switch
            {
                DGLabConnectionState.Connected => "已配对（可下发指令）",
                DGLabConnectionState.WaitingForPeer => "已连接服务器，等待 APP 接入",
                DGLabConnectionState.Connecting => "连接中…",
                _ => "未连接"
            };
        }

        if (_target != null)
        {
            var targetId = plugin?.Relay?.TargetId;
            _target.Text = targetId != null
                ? $"配对：在 DG-LAB APP 中输入 tid = {targetId}\n或访问 {DGLabConfig.RelayServerUrl.Value}?tid={targetId}"
                : "";
        }

        if (_battery != null)
        {
            var slot = plugin?.SlotId;
            var power = plugin?.BatteryLevel ?? -1;
            _battery.Text = power >= 0
                ? $"设备：{slot}  电量：{power}%"
                : (slot != null ? $"设备：{slot}" : "");
        }

        var enabled = DGLabConfig.Enable.Value;
        if (_enableButton != null)
        {
            _enableButton.Text = enabled ? "已启用" : "已禁用";
            _enableButton.ButtonColor = enabled ? ActiveColor : InactiveColor;
        }

        if (_relayUrl != null) _relayUrl.Value = DGLabConfig.RelayServerUrl.Value;
        if (_channel != null) _channel.SetValue(DGLabConfig.Channel.Value);
        if (_ryo != null) _ryo.Value = DGLabConfig.RyoStrength.Value.ToString(CultureInfo.InvariantCulture);
        if (_ka != null) _ka.Value = DGLabConfig.KaStrength.Value.ToString(CultureInfo.InvariantCulture);
        if (_fuka != null) _fuka.Value = DGLabConfig.FukaStrength.Value.ToString(CultureInfo.InvariantCulture);
        if (_drop != null) _drop.Value = DGLabConfig.DropStrength.Value.ToString(CultureInfo.InvariantCulture);
        if (_duration != null) _duration.Value = DGLabConfig.PulseDurationMs.Value.ToString(CultureInfo.InvariantCulture);
        if (_waveFreq != null) _waveFreq.Value = DGLabConfig.WaveFrequency.Value.ToString(CultureInfo.InvariantCulture);
        if (_waveIntensity != null) _waveIntensity.Value = DGLabConfig.WaveIntensity.Value.ToString(CultureInfo.InvariantCulture);
    }

    private static void Hide()
    {
        _channel?.CloseDropDown();
    }

    private static void ToggleEnable()
    {
        var enabled = !DGLabConfig.Enable.Value;
        DGLabConfig.Enable.Value = enabled;
        if (!enabled) TnTRFModDGLab.Instance?.Disconnect();
        Refresh();
    }

    private static void Connect()
    {
        var plugin = TnTRFModDGLab.Instance;
        if (plugin == null) return;
        _ = Task.Run(plugin.ConnectAsync);
    }

    private static void Disconnect()
    {
        TnTRFModDGLab.Instance?.Disconnect();
    }

    private static void TestPulse()
    {
        TnTRFModDGLab.Instance?.SendTestPulse();
    }

    private static void OnChannelChanged(string value)
    {
        DGLabConfig.Channel.Value = value;
        TnTRFModDGLab.Instance?.ApplyWaveformToDevice();
    }

    private static TextFieldUi AddStringRow(ScrollContainerUi container, string label, string initial,
        Action<string> onSave)
    {
        var field = AddRow(container, label, initial);
        field.AddOnEndEditListener(value => onSave(value));
        return field;
    }

    private static TextFieldUi AddIntRow(ScrollContainerUi container, string label, Func<int> get, Action<int> set,
        int min, int max)
    {
        var field = AddRow(container, label, get().ToString(CultureInfo.InvariantCulture));
        field.AddOnEndEditListener(text =>
        {
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                set(Math.Clamp(value, min, max));
            field.Value = get().ToString(CultureInfo.InvariantCulture);
        });
        return field;
    }

    private static TextFieldUi AddRow(ScrollContainerUi container, string label, string initial)
    {
        var row = new FrameUi { Size = new Vector2(650f, 56f), FrameColor = RowColor };
        container.AddChild(row);

        var labelText = new TextUi { Text = label, FontSize = 20f, Color = Color.white };
        row.AddChild(labelText);
        labelText.Position = new Vector2(16f, 18f);

        var field = new TextFieldUi { Size = new Vector2(200f, 44f), Placeholder = "输入数值" };
        row.AddChild(field);
        field.Position = new Vector2(430f, 6f);
        field.Value = initial;
        return field;
    }
}
