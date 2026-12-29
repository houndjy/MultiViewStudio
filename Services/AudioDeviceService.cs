using NAudio.CoreAudioApi;

namespace MultiViewStudio.Services;

public record AudioOutputDeviceInfo(string Id, string FriendlyName);

public static class AudioDeviceService
{
    public static List<AudioOutputDeviceInfo> GetOutputDevices()
    {
        var list = new List<AudioOutputDeviceInfo>
        {
            new("", "시스템 기본 출력 장치")
        };

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            foreach (var dev in devices)
            {
                using (dev)
                {
                    list.Add(new AudioOutputDeviceInfo(dev.ID, dev.FriendlyName));
                }
            }
        }
        catch { }

        return list;
    }

    public static MMDevice? ResolveDevice(string? deviceId)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                try { return enumerator.GetDevice(deviceId); } catch { }
            }
            return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }
        catch
        {
            return null;
        }
    }
}
