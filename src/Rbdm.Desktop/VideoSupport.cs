using System.Net.Http;
using Rbdm.Core;

namespace Rbdm.Desktop;

/// <summary>Prepara yt-dlp, FFmpeg e Node.js em segundo plano; refaz a tentativa se a rede falhar.</summary>
internal static class VideoSupport
{
    private static readonly HttpClient Client = CreateClient();
    private static int retrying;

    private static HttpClient CreateClient()
    {
        var client = AppUpdates.CreateClient();
        client.Timeout = TimeSpan.FromMinutes(30);
        return client;
    }

    public static void Start()
    {
        if (!VideoTools.Supported || VideoTools.Missing().Length == 0) return;
        _ = VideoTools.PrepareAsync(Client).ContinueWith(task =>
        {
            // Sem rede ou com falha: tenta de novo em 5 minutos, sem incomodar o usuário.
            if (task.IsFaulted && Interlocked.Exchange(ref retrying, 1) == 0)
                _ = Task.Delay(TimeSpan.FromMinutes(5)).ContinueWith(_ => { retrying = 0; Start(); });
            _ = task.Exception;
        }, TaskScheduler.Default);
    }
}
