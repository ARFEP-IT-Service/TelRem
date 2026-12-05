using System.Security.Cryptography;
using System.Text;

namespace TelRem.Client.Services;

/// <summary>
/// Sorgt dafür, dass pro Datenordner nur eine TelRem-Instanz läuft (zwei würden sich dieselben
/// SIP-Konten streitig machen). Ein zweiter Start holt stattdessen das Fenster der ersten nach vorn.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showSignal;
    private readonly bool _isFirst;
    private volatile bool _disposed;

    public SingleInstance()
    {
        // Eigener Name je Datenordner, damit Tests und portable Kopien parallel laufen können
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppPaths.DataDir.ToUpperInvariant())), 0, 8);
        _mutex = new Mutex(initiallyOwned: true, $"TelRem.Client.{id}", out _isFirst);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $"TelRem.Client.{id}.Show");
    }

    public bool IsFirst => _isFirst;

    /// <summary>Bittet die bereits laufende Instanz, ihr Fenster zu zeigen.</summary>
    public void SignalFirst() => _showSignal.Set();

    /// <summary>Ruft <paramref name="show"/> (auf einem Hintergrund-Thread) auf, wenn ein zweiter Start versucht wurde.</summary>
    public void Listen(Action show)
    {
        new Thread(() =>
        {
            while (_showSignal.WaitOne() && !_disposed) show();
        })
        { IsBackground = true, Name = "SingleInstance" }.Start();
    }

    public void Dispose()
    {
        _disposed = true;
        _showSignal.Set(); // Wartenden Thread beenden
        if (_isFirst) _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
