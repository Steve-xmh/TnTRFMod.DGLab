#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Logging;

namespace TnTRFMod.DGLab.Relay;

/// <summary>DG-Lab 中继连接状态。</summary>
public enum DGLabConnectionState
{
    /// <summary>未连接。</summary>
    Disconnected,

    /// <summary>正在连接中继服务器。</summary>
    Connecting,

    /// <summary>已连接中继服务器，等待 APP 接入。</summary>
    WaitingForPeer,

    /// <summary>已配对，可下发控制指令。</summary>
    Connected,
}

/// <summary>APP 暴露的设备信息。</summary>
public sealed class DeviceInfo
{
    public string SlotId { get; init; } = "";
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";

    /// <summary>电量 (0~100)，未读取时为 -1。</summary>
    public int Power { get; set; } = -1;

    public int IntensityA { get; set; }
    public int IntensityB { get; set; }
}

/// <summary>
/// 基于 DG-LAB 4「V4 WebSocket 中继协议」的客户端（纯 .NET，不依赖 WinRT）。
/// 协议参考：https://github.com/dungeonlab-open/dglab-kit
///
/// 连接流程：
/// 1. 控制方连接 wss://trex.dungeon-lab.cn/v4，服务器返回 hello 帧，其中的 clientId 即 targetId；
/// 2. APP 通过 wss://trex.dungeon-lab.cn/v4?tid=targetId 接入；
/// 3. APP 接入后上报 devices.snapshot，控制方据此拿到设备 slotId；
/// 4. 控制方通过 device.op RPC 下发强度 / 波形操作。
/// </summary>
public sealed class DGLabRelayClient : IDisposable
{
    private readonly ManualLogSource _log;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonNode?>> _pending = new();
    private int _reqCounter;

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;

    /// <summary>当前控制方 ID，APP 使用它接入。</summary>
    public string? TargetId { get; private set; }

    /// <summary>已配对的 APP clientId（取第一个接入的 APP）。</summary>
    public string? PairedClientId { get; private set; }

    /// <summary>已接入的 APP clientId 列表。</summary>
    public List<string> ClientIds { get; } = new();

    /// <summary>当前设备列表。</summary>
    public List<DeviceInfo> Devices { get; } = new();

    public DGLabConnectionState State { get; private set; } = DGLabConnectionState.Disconnected;

    public event EventHandler<DGLabConnectionState>? ConnectionStateChanged;
    public event EventHandler<string>? TargetIdChanged;
    public event EventHandler<string>? ClientAttached;
    public event EventHandler? ClientDisconnected;
    public event EventHandler? DevicesChanged;

    public DGLabRelayClient(ManualLogSource log)
    {
        _log = log;
    }

    public bool IsConnected => State == DGLabConnectionState.Connected && _ws?.State == WebSocketState.Open;

    public async Task<bool> ConnectAsync(string url)
    {
        Disconnect();
        SetState(DGLabConnectionState.Connecting);
        try
        {
            _cts = new CancellationTokenSource();
            _ws = new ClientWebSocket();
            await _ws.ConnectAsync(new Uri(url), _cts.Token);
            _receiveTask = ReceiveLoopAsync(_cts.Token);
            SetState(DGLabConnectionState.WaitingForPeer);
            return true;
        }
        catch (Exception ex)
        {
            _log.LogError($"连接中继服务器失败: {ex.Message}");
            Disconnect();
            return false;
        }
    }

    public void Disconnect()
    {
        try
        {
            _cts?.Cancel();
            if (_ws != null && _ws.State != WebSocketState.Closed && _ws.State != WebSocketState.Aborted)
                _ws.Abort();
            _ws?.Dispose();
        }
        catch
        {
            // 忽略清理异常
        }

        _ws = null;
        _cts = null;
        _receiveTask = null;
        TargetId = null;
        PairedClientId = null;
        ClientIds.Clear();
        Devices.Clear();
        foreach (var kvp in _pending)
            kvp.Value.TrySetCanceled();
        _pending.Clear();
        SetState(DGLabConnectionState.Disconnected);
    }

    public IReadOnlyList<DeviceInfo> GetDevicesSnapshot()
    {
        lock (Devices) return Devices.ToArray();
    }

    private void SetState(DGLabConnectionState state)
    {
        if (State == state) return;
        State = state;
        ConnectionStateChanged?.Invoke(this, state);
    }

    // ---------------------------------------------------------------------
    // 接收循环
    // ---------------------------------------------------------------------

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        var sb = new StringBuilder();
        try
        {
            while (!token.IsCancellationRequested && _ws?.State == WebSocketState.Open)
            {
                var result = await _ws.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;
                if (result.MessageType != WebSocketMessageType.Text)
                    continue;

                sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                if (!result.EndOfMessage)
                    continue;

                HandleFrame(sb.ToString());
                sb.Clear();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.LogError($"中继接收异常: {ex.Message}");
        }
        finally
        {
            if (_cts != null && !_cts.IsCancellationRequested)
            {
                _log.LogWarning("中继连接已断开");
                Disconnect();
            }
        }
    }

    // ---------------------------------------------------------------------
    // 帧处理
    // ---------------------------------------------------------------------

    private void HandleFrame(string text)
    {
        try
        {
            var frame = JsonNode.Parse(text)?.AsObject();
            if (frame == null) return;

            switch ((string?)frame["type"])
            {
                case "hello":
                {
                    TargetId = (string?)frame["clientId"];
                    if (TargetId != null)
                    {
                        _log.LogInfo($"已连接中继服务器，targetId = {TargetId}");
                        TargetIdChanged?.Invoke(this, TargetId);
                    }
                    break;
                }

                case "client_attached":
                {
                    var clientId = (string?)frame["clientId"];
                    if (clientId != null)
                    {
                        lock (ClientIds)
                        {
                            if (!ClientIds.Contains(clientId))
                                ClientIds.Add(clientId);
                        }
                        PairedClientId ??= clientId;
                        _log.LogInfo($"APP 已接入: {clientId}");
                        ClientAttached?.Invoke(this, clientId);
                        SetState(DGLabConnectionState.Connected);
                    }
                    break;
                }

                case "client_disconnected":
                {
                    var clientId = (string?)frame["clientId"];
                    if (clientId != null)
                    {
                        lock (ClientIds) ClientIds.Remove(clientId);
                        if (PairedClientId == clientId)
                            PairedClientId = ClientIds.Count > 0 ? ClientIds[0] : null;
                        _log.LogInfo($"APP 已断开: {clientId}");
                        ClientDisconnected?.Invoke(this, EventArgs.Empty);
                        if (PairedClientId == null)
                            SetState(DGLabConnectionState.WaitingForPeer);
                    }
                    break;
                }

                case "message":
                    HandleAppMessage(frame);
                    break;

                case "idle_timeout":
                    _log.LogWarning("中继服务器空闲超时");
                    break;

                case "error":
                    _log.LogWarning($"中继服务器错误: {text}");
                    break;

                // heartbeat / ping / pong 无需处理
            }
        }
        catch (Exception ex)
        {
            _log.LogError($"处理中继帧失败: {ex.Message}");
        }
    }

    private void HandleAppMessage(JsonObject frame)
    {
        var data = frame["data"]?.AsObject();
        if (data == null) return;

        switch ((string?)data["t"])
        {
            case "resp":
            {
                var reqId = (string?)data["reqId"];
                if (reqId == null) break;
                if (_pending.TryRemove(reqId, out var tcs))
                {
                    if (data["error"] != null)
                        tcs.TrySetException(new Exception($"RPC 错误: {data["error"]}"));
                    else
                        tcs.TrySetResult(data["result"]);
                }
                break;
            }

            case "ev":
                HandleEvent((string?)data["ev"], data);
                break;
        }
    }

    private void HandleEvent(string? ev, JsonObject data)
    {
        switch (ev)
        {
            case "devices.snapshot":
                lock (Devices)
                {
                    Devices.Clear();
                    var arr = data["devices"]?.AsArray();
                    if (arr != null)
                        foreach (var node in arr)
                            Devices.Add(ParseDevice(node));
                }
                DevicesChanged?.Invoke(this, EventArgs.Empty);
                break;

            case "devices.patch":
                lock (Devices)
                {
                    var removed = data["removed"]?.AsArray();
                    if (removed != null)
                        foreach (var node in removed)
                            Devices.RemoveAll(d => d.SlotId == (string?)node);

                    var added = data["added"]?.AsArray();
                    if (added != null)
                        foreach (var node in added)
                            Devices.Add(ParseDevice(node));
                }
                DevicesChanged?.Invoke(this, EventArgs.Empty);
                break;

            case "slots.patch":
                lock (Devices)
                {
                    var slots = data["slots"]?.AsArray();
                    if (slots != null)
                    {
                        foreach (var slotNode in slots)
                        {
                            var slot = slotNode?.AsObject();
                            var slotId = (string?)slot?["slotId"];
                            var props = slot?["props"]?.AsObject();
                            if (slotId == null || props == null) continue;
                            var device = Devices.Find(d => d.SlotId == slotId);
                            if (device == null) continue;
                            if (props["power"] != null) device.Power = (int)props["power"]!;
                            if (props["intensityA"] != null) device.IntensityA = (int)props["intensityA"]!;
                            if (props["intensityB"] != null) device.IntensityB = (int)props["intensityB"]!;
                        }
                    }
                }
                DevicesChanged?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private static DeviceInfo ParseDevice(JsonNode? node)
    {
        var obj = node?.AsObject();
        var props = obj?["props"]?.AsObject();
        return new DeviceInfo
        {
            SlotId = (string?)obj?["slotId"] ?? "",
            Name = (string?)obj?["name"] ?? "",
            Type = (string?)obj?["type"] ?? "",
            Power = props != null && props["power"] != null ? (int)props["power"]! : -1,
            IntensityA = props != null && props["intensityA"] != null ? (int)props["intensityA"]! : 0,
            IntensityB = props != null && props["intensityB"] != null ? (int)props["intensityB"]! : 0,
        };
    }

    // ---------------------------------------------------------------------
    // 发送
    // ---------------------------------------------------------------------

    private string NextReqId() => $"req-{Interlocked.Increment(ref _reqCounter)}";

    private async Task SendRawAsync(JsonObject frame)
    {
        if (_ws == null || _ws.State != WebSocketState.Open)
            throw new InvalidOperationException("中继服务器未连接");

        var bytes = Encoding.UTF8.GetBytes(frame.ToJsonString());
        await _sendLock.WaitAsync();
        try
        {
            await _ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>发送 RPC 请求并等待对应响应（devices.get / ping / device.op.clear 等）。</summary>
    private async Task<JsonNode?> SendRequestAsync(string clientId, JsonObject appMessage, int timeoutMs = 8000)
    {
        var reqId = NextReqId();
        appMessage["reqId"] = reqId;
        var outer = new JsonObject
        {
            ["type"] = "message",
            ["clientId"] = clientId,
            ["data"] = appMessage
        };

        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[reqId] = tcs;
        await SendRawAsync(outer);

        var completed = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        if (completed != tcs.Task)
        {
            _pending.TryRemove(reqId, out _);
            throw new TimeoutException($"RPC 超时: {appMessage["m"]}");
        }

        return await tcs.Task;
    }

    /// <summary>下发 device.op 操作（任务式 RPC，不会立刻响应，只发送不等待）。</summary>
    private async Task SendOpAsync(string clientId, JsonObject deviceOp)
    {
        var appMessage = new JsonObject
        {
            ["t"] = "req",
            ["m"] = "device.op",
            ["data"] = deviceOp
        };
        var reqId = NextReqId();
        appMessage["reqId"] = reqId;
        var outer = new JsonObject
        {
            ["type"] = "message",
            ["clientId"] = clientId,
            ["data"] = appMessage
        };
        await SendRawAsync(outer);
    }

    // ---------------------------------------------------------------------
    // 高层操作
    // ---------------------------------------------------------------------

    /// <summary>请求 APP 的设备列表（devices.get）。</summary>
    public async Task RequestDevicesAsync(string clientId)
    {
        await SendRequestAsync(clientId, new JsonObject { ["t"] = "req", ["m"] = "devices.get" });
    }

    /// <summary>设置临时强度（t=4），持续 durationMs 后自动回到 0。</summary>
    public async Task SetTempIntensityAsync(string clientId, string slotId, int channel, int strength, int durationMs)
    {
        await SendOpAsync(clientId, new JsonObject
        {
            ["s"] = slotId,
            ["t"] = 4,
            ["c"] = channel,
            ["v"] = Math.Clamp(strength, 0, 200),
            ["d"] = Math.Max(0, durationMs)
        });
    }

    /// <summary>将通道绝对强度置为 0（t=7）。</summary>
    public async Task SetIntensityZeroAsync(string clientId, string slotId, int channel)
    {
        await SendOpAsync(clientId, new JsonObject
        {
            ["s"] = slotId,
            ["t"] = 7,
            ["c"] = channel,
            ["v"] = 0
        });
    }

    /// <summary>下发波形帧（t=0，AppendPulseData）。</summary>
    public async Task SendPulseAsync(string clientId, string slotId, int channel, IReadOnlyList<string> frames, int durationMs)
    {
        var arr = new JsonArray();
        foreach (var frame in frames)
            arr.Add(frame);

        await SendOpAsync(clientId, new JsonObject
        {
            ["s"] = slotId,
            ["t"] = 0,
            ["c"] = channel,
            ["d"] = Math.Max(0, durationMs),
            ["v"] = arr
        });
    }

    /// <summary>清理指定设备的指定通道任务（device.op.clear）。</summary>
    public async Task ClearChannelAsync(string clientId, string slotId, int channel)
    {
        await SendRequestAsync(clientId, new JsonObject
        {
            ["t"] = "req",
            ["m"] = "device.op.clear",
            ["data"] = new JsonObject { ["s"] = slotId, ["c"] = channel }
        });
    }

    public void Dispose()
    {
        Disconnect();
    }
}
