using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Echobox.Audio;

/// <summary>
/// Prévient quand un périphérique audio apparaît, disparaît ou change d'état
/// (casque sans fil rallumé, câble USB rebranché…). Les événements arrivent sur un thread système.
/// </summary>
public sealed class DeviceWatcher : IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly Action _changed;

    public DeviceWatcher(Action changed)
    {
        _changed = changed;
        _enumerator.RegisterEndpointNotificationCallback(this);
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) => _changed();
    public void OnDeviceAdded(string pwstrDeviceId) => _changed();
    public void OnDeviceRemoved(string deviceId) => _changed();
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => _changed();
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        try { _enumerator.UnregisterEndpointNotificationCallback(this); } catch { }
        _enumerator.Dispose();
    }
}
