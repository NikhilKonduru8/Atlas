using System.IO;
using System.Net.Http;
using NAudio.Wave;
using SherpaOnnx;

namespace Atlas;

/// <summary>
/// The microphone, open only while a recording is in progress. Captures 16 kHz mono (what Parakeet wants).
/// </summary>
internal sealed class AudioRecorder
{
    public const int SampleRate = 16_000;

    /// <summary>RMS level 0…1 while capturing (raised on a background thread).</summary>
    public event Action<float>? Level;

    private WaveInEvent? wave;
    private readonly List<float> captured = [];
    private readonly object gate = new();
    private bool capturing;

    public static List<(int Number, string Name)> Devices()
    {
        var list = new List<(int, string)>();
        for (int i = 0; i < WaveInEvent.DeviceCount; i++)
        {
            try { list.Add((i, WaveInEvent.GetCapabilities(i).ProductName)); } catch { }
        }
        return list;
    }

    public void Start()
    {
        Stop();
        lock (gate) { captured.Clear(); capturing = true; }
        int device = Settings.Data.MicrophoneDevice;
        if (device >= WaveInEvent.DeviceCount) device = -1;
        if (WaveInEvent.DeviceCount == 0) throw new InvalidOperationException("No microphone found.");
        var w = new WaveInEvent
        {
            DeviceNumber = device,
            WaveFormat = new WaveFormat(SampleRate, 16, 1),
            BufferMilliseconds = 40,
            NumberOfBuffers = 4,
        };
        w.DataAvailable += OnData;
        w.StartRecording();
        wave = w;
    }

    public float[] Stop()
    {
        var w = wave;
        wave = null;
        if (w != null)
        {
            try { w.StopRecording(); } catch { }
            w.DataAvailable -= OnData;
            w.Dispose();
        }
        float[] result;
        lock (gate)
        {
            capturing = false;
            result = captured.ToArray();
            captured.Clear();
        }
        // For end-to-end tests only: ATLAS_TEST_AUDIO=file.wav stands in for what the mic heard.
        if (w != null && Environment.GetEnvironmentVariable("ATLAS_TEST_AUDIO") is { Length: > 0 } wav && System.IO.File.Exists(wav))
            result = Transcriber.ReadWav(wav);
        return result;
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        int count = e.BytesRecorded / 2;
        if (count == 0) return;
        var samples = new float[count];
        double sum = 0;
        for (int i = 0; i < count; i++)
        {
            float v = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
            samples[i] = v;
            sum += v * v;
        }
        lock (gate)
        {
            if (!capturing) return;
            captured.AddRange(samples);
        }
        Level?.Invoke((float)Math.Min(1, Math.Sqrt(sum / count) * 12));
    }
}

/// <summary>
/// On-device speech-to-text with NVIDIA Parakeet TDT 0.6B (English) via sherpa-onnx (ONNX Runtime, CPU).
/// Downloaded once (~660 MB), loaded at launch and kept warm.
/// </summary>
internal sealed class Transcriber : IDisposable
{
    public const string ModelFolderName = "parakeet-tdt-0.6b-v2-int8";
    private const string BaseUrl = "https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/resolve/main/";
    private static readonly string[] Files = ["tokens.txt", "joiner.int8.onnx", "decoder.int8.onnx", "encoder.int8.onnx"];

    private OfflineRecognizer? recognizer;
    private readonly SemaphoreSlim gate = new(1, 1);

    public string ModelName => "Parakeet TDT 0.6B";
    public bool IsReady => recognizer != null;

    public static string ModelDir => Path.Combine(Paths.Models, ModelFolderName);

    public static bool IsDownloaded() => Files.All(f => File.Exists(Path.Combine(ModelDir, f)));

    /// <summary>Downloads (first run only), loads, and warms up the model. Returns the load time in seconds.</summary>
    public async Task<double> Load(Action<string>? progress = null)
    {
        var start = DateTime.UtcNow;
        if (!IsDownloaded()) await Download(progress);

        progress?.Invoke("Loading the speech model…");
        await Task.Run(() =>
        {
            var config = new OfflineRecognizerConfig();
            config.FeatConfig.SampleRate = AudioRecorder.SampleRate;
            config.FeatConfig.FeatureDim = 80;
            config.ModelConfig.Transducer.Encoder = Path.Combine(ModelDir, "encoder.int8.onnx");
            config.ModelConfig.Transducer.Decoder = Path.Combine(ModelDir, "decoder.int8.onnx");
            config.ModelConfig.Transducer.Joiner = Path.Combine(ModelDir, "joiner.int8.onnx");
            config.ModelConfig.Tokens = Path.Combine(ModelDir, "tokens.txt");
            config.ModelConfig.ModelType = "nemo_transducer";
            config.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
            config.ModelConfig.Provider = "cpu";
            config.ModelConfig.Debug = 0;
            config.DecodingMethod = "greedy_search";
            var loaded = new OfflineRecognizer(config);

            // Warm-up pass: the first inference is noticeably slower than later ones.
            using var stream = loaded.CreateStream();
            stream.AcceptWaveform(AudioRecorder.SampleRate, new float[AudioRecorder.SampleRate]);
            loaded.Decode(stream);
            recognizer = loaded;
        });
        return (DateTime.UtcNow - start).TotalSeconds;
    }

    private static async Task Download(Action<string>? progress)
    {
        Directory.CreateDirectory(ModelDir);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Atlas-Windows/0.3");
        foreach (var name in Files)
        {
            var target = Path.Combine(ModelDir, name);
            if (File.Exists(target)) continue;
            var part = target + ".part";
            using var response = await http.GetAsync(BaseUrl + name, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? 0;
            await using (var input = await response.Content.ReadAsStreamAsync())
            await using (var output = File.Create(part))
            {
                var buffer = new byte[1 << 16];
                long done = 0;
                var lastReport = DateTime.MinValue;
                int read;
                while ((read = await input.ReadAsync(buffer)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read));
                    done += read;
                    if (total > 10_000_000 && DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(400))
                    {
                        lastReport = DateTime.UtcNow;
                        progress?.Invoke($"Downloading the on-device speech model… {done * 100 / total}%");
                    }
                }
            }
            File.Move(part, target, overwrite: true);
        }
    }

    /// <summary>Transcribes 16 kHz mono samples. Thread-safe; runs off the UI thread.</summary>
    public async Task<string> Transcribe(float[] samples)
    {
        var r = recognizer ?? throw new InvalidOperationException("The speech model isn't loaded yet.");
        await gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                // Very short clips decode poorly; pad with silence up to one second (plus a little tail).
                int length = Math.Max(samples.Length + AudioRecorder.SampleRate / 5, AudioRecorder.SampleRate);
                var padded = new float[length];
                Array.Copy(samples, padded, samples.Length);
                using var stream = r.CreateStream();
                stream.AcceptWaveform(AudioRecorder.SampleRate, padded);
                r.Decode(stream);
                return Clean(stream.Result.Text);
            });
        }
        finally { gate.Release(); }
    }

    private static string Clean(string text)
    {
        text = text.Trim();
        // Parakeet emits a lone "." or similar for silence.
        if (text.Length <= 1 && !char.IsLetterOrDigit(text.FirstOrDefault())) return "";
        return text;
    }

    public void Dispose() => recognizer?.Dispose();

    /// <summary>Reads a WAV file and converts it to 16 kHz mono floats (for --transcribe).</summary>
    public static float[] ReadWav(string path)
    {
        using var reader = new AudioFileReader(path);
        ISampleProvider provider = reader;
        if (provider.WaveFormat.Channels > 1) provider = new NAudio.Wave.SampleProviders.StereoToMonoSampleProvider(provider);
        if (provider.WaveFormat.SampleRate != AudioRecorder.SampleRate)
            provider = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(provider, AudioRecorder.SampleRate);
        var all = new List<float>();
        var buffer = new float[16_000];
        int read;
        while ((read = provider.Read(buffer.AsSpan())) > 0) all.AddRange(buffer.AsSpan(0, read).ToArray());
        return [.. all];
    }
}
