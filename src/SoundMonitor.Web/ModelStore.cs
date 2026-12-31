using System.Security.Cryptography;
using SoundMonitor.Core.Recognition;

namespace SoundMonitor.Web;

/// <summary>Google's ready-made sound model. It is not in the repository; it is downloaded once and then works offline.</summary>
public sealed class ModelStore(IWebHostEnvironment env, IHttpClientFactory http)
{
    // one fixed version, so the checksums always match
    const string Source = "https://huggingface.co/audiomagic/yamnet-onnx/resolve/f25b741c2f0bdc6d7e6db24b5fddda23347dbafd/";
    static readonly (string File, string Sha256)[] Files =
    [
        (Recognizer.NamesFile, "cdf24d193e196d9e95912a2667051ae203e92a2ba09449218ccb40ef787c6df2"),
        (Recognizer.ModelFile, "d3835ffbbd4a1bb3e777f0ca217b5007907f5171dd5d17c4236b95b2af8f908e")
    ];

    string Folder { get; } = Path.Combine(env.ContentRootPath, "storage", "models", "yamnet");
    public bool Installed => Recognizer.Installed(Folder);
    public Recognizer Open() => new(Folder);

    public async Task Download(CancellationToken ct)
    {
        Directory.CreateDirectory(Folder);
        using var c = http.CreateClient();
        c.Timeout = TimeSpan.FromMinutes(5);
        foreach (var (file, sha) in Files)
        {
            var b = await c.GetByteArrayAsync(Source + file, ct);
            if (Convert.ToHexStringLower(SHA256.HashData(b)) != sha) throw new InvalidDataException($"{file} is not the expected file, so it was not saved.");
            await File.WriteAllBytesAsync(Path.Combine(Folder, file), b, ct);
        }
    }
}
