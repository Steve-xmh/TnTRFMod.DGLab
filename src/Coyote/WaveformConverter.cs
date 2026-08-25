using System;

namespace TnTRFMod.DGLab.Coyote;

/// <summary>
/// 波形频率换算与帧构建工具。
/// 程序内部可将频率输入值范围限制在 (10 ~ 1000)，再通过本工具换算为发送给脉冲主机的频率值 (10 ~ 240)。
/// </summary>
public static class WaveformConverter
{
    /// <summary>
    /// 将程序内部的波形频率输入值 (10 ~ 1000) 换算为发送给脉冲主机的频率值 (10 ~ 240)。
    /// </summary>
    /// <param name="input">程序内部频率输入值。</param>
    /// <returns>换算后的波形频率。</returns>
    public static int ConvertFrequency(int input)
    {
        return input switch
        {
            >= 10 and <= 100 => input,
            >= 101 and <= 600 => (input - 100) / 5 + 100,
            >= 601 and <= 1000 => (input - 600) / 10 + 200,
            _ => 10,
        };
    }

    /// <summary>
    /// 构建一帧 V3 波形帧（8 字节：4 个频率 + 4 个强度），以十六进制字符串返回。
    /// 可直接作为 V4 AppendPulseData (t=0) 的 v 数组元素。
    /// </summary>
    /// <param name="frequency">频率 (10 ~ 240)。</param>
    /// <param name="intensity">强度 (0 ~ 100)。</param>
    public static string BuildFrame(int frequency, int intensity)
    {
        var bytes = new byte[8];
        for (var i = 0; i < 4; i++)
            bytes[i] = (byte)Math.Clamp(frequency, 10, 240);
        for (var i = 4; i < 8; i++)
            bytes[i] = (byte)Math.Clamp(intensity, 0, 100);
        return Convert.ToHexString(bytes);
    }
}
