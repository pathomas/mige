using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using DngSharp.Dng.Sdk.Gpu;
using Mige.Codecs.Avif;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Codecs.Heif;
using Mige.Codecs.JpegXl;
using Mige.Codecs.Jpegli;
using Mige.Codecs.LibRaw;
using Mige.Core;

namespace Mige.Cli;

internal sealed class ServeServer
{
    internal const int ProtocolVersion = 1;
    private static readonly object OutputLock = new();
    private readonly DecoderRegistry _decoders;
    private readonly EncoderRegistry _encoders;
    private readonly GpuDngRenderBackend? _gpu;
    private readonly DngDecodeOptions _startupDngOptions;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active = new();

    internal ServeServer(
        DecoderRegistry decoders,
        EncoderRegistry encoders,
        GpuDngRenderBackend? gpu = null,
        DngDecodeOptions? startupDngOptions = null)
    {
        _decoders = decoders;
        _encoders = encoders;
        _gpu = gpu;
        _startupDngOptions = startupDngOptions ?? DngDecodeOptions.Default;
    }

    internal async Task<int> RunAsync(int maxJobs)
    {
        string version = typeof(ServeServer).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
        WriteLine(new JsonObject
        {
            ["protocol"] = ProtocolVersion,
            ["ready"] = true,
            ["version"] = version
        });

        using var jobs = new SemaphoreSlim(Math.Max(1, maxJobs), Math.Max(1, maxJobs));
        var running = new List<Task<JsonObject>>();
        bool shuttingDown = false;

        while (!shuttingDown)
        {
            string? line = await Console.In.ReadLineAsync();
            if (line is null)
            {
                shuttingDown = true;
                break;
            }

            if (line.Length == 0) continue;
            DrainCompleted(running);

            if (!TryParse(line, out JsonObject? request, out JsonObject? invalid))
            {
                WriteLine(invalid!);
                continue;
            }

            if (request!["command"] is not JsonValue commandNode
                || !commandNode.TryGetValue<string>(out string? commandText)
                || string.IsNullOrWhiteSpace(commandText))
            {
                WriteLine(new JsonObject
                {
                    ["id"] = request["id"]?.DeepClone(),
                    ["ok"] = false,
                    ["error"] = "invalid-request",
                    ["message"] = "command must be a string."
                });
                continue;
            }
            string command = commandText.ToLowerInvariant();
            if (command is "ping")
            {
                WriteLine(new JsonObject
                {
                    ["id"] = request["id"]?.DeepClone(),
                    ["ok"] = true
                });
                continue;
            }

            if (command is "cancel")
            {
                string? id = RequestIdText(request);
                if (id is not null && _active.TryGetValue(id, out CancellationTokenSource? cancellationSource))
                {
                    cancellationSource.Cancel();
                    WriteLine(new JsonObject { ["id"] = request["id"]?.DeepClone(), ["ok"] = true, ["cancelled"] = true });
                }
                else
                {
                    WriteLine(new JsonObject
                    {
                        ["id"] = request["id"]?.DeepClone(),
                        ["ok"] = false,
                        ["error"] = "cancelled",
                        ["message"] = "No conversion is active for that id."
                    });
                }
                continue;
            }

            if (command is "shutdown")
            {
                WriteLine(new JsonObject
                {
                    ["id"] = request["id"]?.DeepClone(),
                    ["ok"] = true,
                    ["shutdown"] = true
                });
                shuttingDown = true;
                break;
            }

            if (command is not "convert")
            {
                WriteLine(new JsonObject
                {
                    ["id"] = request["id"]?.DeepClone(),
                    ["ok"] = false,
                    ["error"] = "unknown-command",
                    ["message"] = $"Unknown command '{command}'."
                });
                continue;
            }

            if (!TryValidateConvert(request, out string? validationError))
            {
                WriteLine(new JsonObject
                {
                    ["id"] = request["id"]?.DeepClone(),
                    ["ok"] = false,
                    ["error"] = "invalid-request",
                    ["message"] = validationError
                });
                continue;
            }

            string requestId = RequestIdText(request) ?? throw new InvalidOperationException("convert id was validated");
            if (_active.ContainsKey(requestId))
            {
                WriteLine(new JsonObject
                {
                    ["id"] = request["id"]?.DeepClone(),
                    ["ok"] = false,
                    ["error"] = "invalid-request",
                    ["message"] = $"Duplicate active id '{requestId}'."
                });
                continue;
            }

            var source = new CancellationTokenSource();
            _active[requestId] = source;
            Task<JsonObject> work = RunConvertAsync(request, jobs, source.Token);
            running.Add(work);
        }

        foreach (CancellationTokenSource source in _active.Values) source.Cancel();
        await WaitAndWriteAsync(running);
        _active.Clear();
        return 0;
    }

    private async Task<JsonObject> RunConvertAsync(JsonObject request, SemaphoreSlim jobs, CancellationToken cancellation)
    {
        string id = RequestIdText(request)!;
        bool acquired = false;
        try
        {
            await jobs.WaitAsync(cancellation);
            acquired = true;
            if (cancellation.IsCancellationRequested)
            {
                return Cancelled(request);
            }

            string input = request["input"]!.GetValue<string>();
            string output = request["output"]!.GetValue<string>();
            var options = ParseOptions(request["options"] as JsonObject);
            if (!File.Exists(input))
            {
                return Failure(request, "file-not-found", $"Input file not found: {input}");
            }

            if (cancellation.IsCancellationRequested) return Cancelled(request);

            string format = options.Format
                ?? (string.IsNullOrEmpty(Path.GetExtension(output))
                    ? string.Empty
                    : Path.GetExtension(output)[1..].ToLowerInvariant());

            if (!BitDepthOption.Check(options.BitDepth, format, _encoders, out string? depthError, out string? depthNote))
            {
                return Failure(request, "invalid-request", depthError!);
            }

            var notes = new List<string>();
            if (depthNote is not null) notes.Add(depthNote);
            if (ColorSpaceOption.BandingNote(options.ColorSpace, options.BitDepth, _encoders) is { } banding)
            {
                notes.Add(banding);
            }

            var decoders = _decoders;
            if (options.DngOptions.DevelopEnabled)
            {
                decoders = CommandDecoders(options.DngOptions, notes);
            }

            var converter = new ImageConverter(decoders, _encoders);
            string directory = Path.GetDirectoryName(Path.GetFullPath(output)) ?? Directory.GetCurrentDirectory();
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                return Failure(request, "file-not-found", $"Output directory not found: {directory}");
            }

            Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory, $".mige-{Guid.NewGuid():N}{Path.GetExtension(output)}");
            IReadOnlyList<string> written;
            ConversionMetadata? metadata = null;
            try
            {
                var encode = new EncodeOptions(
                    Quality: options.Quality,
                    Lossless: options.Lossless,
                    BitDepth: options.BitDepth,
                    ColorSpace: options.ColorSpace);

                if (options.AllImages)
                {
                    string stem = temp[..^Path.GetExtension(temp).Length];
                    written = converter.ConvertAll(input, temp, format, encode, notes.Add);
                }
                else
                {
                    metadata = converter.ConvertWithMetadata(input, temp, format, encode, notes.Add);
                    written = metadata.Paths;
                }

                if (cancellation.IsCancellationRequested)
                {
                    DeleteFiles(written);
                    return Cancelled(request);
                }

                IReadOnlyList<string> finalPaths = MoveTempOutputs(written, output, options.AllImages);
                written = finalPaths;
            }
            catch (Exception ex)
            {
                if (ex is OperationCanceledException || cancellation.IsCancellationRequested)
                {
                    DeleteTempSet(directory, temp);
                    return Cancelled(request);
                }
                DeleteTempSet(directory, temp);
                return Failure(request, MapError(ex), ex.Message);
            }
            var result = new JsonObject
            {
                ["id"] = request["id"]?.DeepClone(),
                ["ok"] = true,
                ["bitDepth"] = options.BitDepth,
                ["colorSpace"] = options.ColorSpace is null
                    ? "source"
                    : ColorSpaceName(options.ColorSpace.Value),
                ["paths"] = new JsonArray(written.Select(path => (JsonNode?)JsonValue.Create(path)).ToArray()),
                ["notes"] = new JsonArray(notes.Select(note => (JsonNode?)JsonValue.Create(note)).ToArray())
            };
            if (metadata is not null)
            {
                result["width"] = metadata.Width;
                result["height"] = metadata.Height;
                result["bitDepth"] = metadata.BitDepth;
                result["colorSpace"] = ColorSpaceName(metadata.ColorSpace);
            }
            return result;
        }
        catch (OperationCanceledException)
        {
            return Cancelled(request);
        }
        catch (Exception ex)
        {
            return Failure(request, MapError(ex), ex.Message);
        }
        finally
        {
            _active.TryRemove(id, out _);
            if (acquired) jobs.Release();
        }
    }

    private DecoderRegistry CommandDecoders(DngDecodeOptions dngOptions, List<string> notes)
    {
        var result = new DecoderRegistry();
        foreach (IImageDecoder decoder in _decoders.Decoders)
        {
            if (decoder is DngImageDecoder)
            {
                result.Register(new DngImageDecoder(_gpu, message => notes.Add(message), dngOptions));
            }
            else
            {
                result.Register(decoder);
            }
        }

        if (!_decoders.Decoders.Any(decoder => decoder is DngImageDecoder))
        {
            result.Register(new DngImageDecoder(_gpu, message => notes.Add(message), dngOptions));
        }
        return result;
    }

    private void DrainCompleted(List<Task<JsonObject>> running)
    {
        for (int i = running.Count - 1; i >= 0; i--)
        {
            Task<JsonObject> task = running[i];
            if (!task.IsCompleted) continue;
            running.RemoveAt(i);
            try
            {
                WriteLine(task.GetAwaiter().GetResult());
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"error: serve worker failed: {ex}");
            }
        }
    }

    private async Task WaitAndWriteAsync(List<Task<JsonObject>> running)
    {
        while (running.Count > 0)
        {
            Task<JsonObject> done = await Task.WhenAny(running);
            running.Remove(done);
            try
            {
                WriteLine(await done);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"error: serve worker failed: {ex}");
            }
        }
    }

    private static IReadOnlyList<string> MoveTempOutputs(IReadOnlyList<string> tempPaths, string output, bool allImages)
    {
        string extension = Path.GetExtension(output);
        string stem = allImages ? output[..^extension.Length] : output[..^extension.Length];
        string[] finalPaths = allImages
            ? [.. tempPaths.Select((_, i) => tempPaths.Count == 1 ? output : $"{stem}-{i + 1}{extension}")]
            : [output];
        var backups = new Dictionary<string, string>(StringComparer.Ordinal);
        var moved = new List<string>();

        try
        {
            for (int i = 0; i < finalPaths.Length; i++)
            {
                string finalPath = finalPaths[i];
                if (File.Exists(finalPath))
                {
                    string backup = Path.Combine(
                        Path.GetDirectoryName(finalPath) ?? Directory.GetCurrentDirectory(),
                        $".mige-backup-{Guid.NewGuid():N}{Path.GetExtension(finalPath)}");
                    File.Move(finalPath, backup);
                    backups[finalPath] = backup;
                }
            }

            for (int i = 0; i < tempPaths.Count; i++)
            {
                File.Move(tempPaths[i], finalPaths[i]);
                moved.Add(finalPaths[i]);
            }

            foreach (string backup in backups.Values)
            {
                try { File.Delete(backup); } catch (IOException) { }
            }
            return finalPaths;
        }
        catch
        {
            foreach (string finalPath in moved)
            {
                try { File.Delete(finalPath); } catch (IOException) { }
            }
            foreach ((string finalPath, string backup) in backups)
            {
                try
                {
                    if (File.Exists(backup)) File.Move(backup, finalPath);
                }
                catch (IOException) { }
            }
            throw;
        }
    }

    private static void DeleteFiles(IReadOnlyList<string> paths)
    {
        foreach (string path in paths.Where(path => Path.Exists(path)))
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    private static void DeleteTempSet(string directory, string temp)
    {
        DeleteFiles([temp]);
        string extension = Path.GetExtension(temp);
        string stem = temp[..^extension.Length];
        try
        {
            foreach (string path in Directory.EnumerateFiles(directory, $"{Path.GetFileName(stem)}-*{extension}"))
            {
                DeleteFiles([path]);
            }
        }
        catch (IOException) { }
    }

    private static JsonObject Cancelled(JsonObject request) => new()
    {
        ["id"] = request["id"]?.DeepClone(),
        ["ok"] = false,
        ["error"] = "cancelled",
        ["message"] = "Conversion was cancelled."
    };

    private static JsonObject Failure(JsonObject request, string code, string message) => new()
    {
        ["id"] = request["id"]?.DeepClone(),
        ["ok"] = false,
        ["error"] = code,
        ["message"] = message
    };

    private static string MapError(Exception ex)
    {
        if (ex is TimeoutException || ex is MigeConversionException
            { InnerException: TimeoutException })
        {
            return "time-limit";
        }
        if (ex is OutOfMemoryException
            || ex is AggregateException aggregate
            && aggregate.Flatten().InnerExceptions.Any(inner => inner is OutOfMemoryException))
        {
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            return "out-of-memory";
        }
        if (ex is AvifNotAvailableException or HeifNotAvailableException
            or JpegliNotAvailableException or JpegXlNotAvailableException
            or LibRawNotAvailableException)
        {
            return "tool-not-available";
        }
        if (ex is FileNotFoundException) return "file-not-found";
        if (ex is UnauthorizedAccessException or IOException) return "io-error";
        if (ex is MigeConversionException && ex.Message.Contains("No registered encoder", StringComparison.OrdinalIgnoreCase))
        {
            return "unknown-format";
        }
        if (ex is MigeConversionException) return "damaged-file";
        return "internal-error";
    }

    private sealed record ParsedOptions(
        string? Format,
        int BitDepth,
        RgbColorSpace? ColorSpace,
        bool AllImages,
        int Quality,
        bool Lossless,
        DngDecodeOptions DngOptions);

    private ParsedOptions ParseOptions(JsonObject? options)
    {
        string? format = TryString(options?["format"], out string? formatValue) ? formatValue?.ToLowerInvariant() : null;
        int bitDepth = TryInt(options?["bitDepth"], out int bit) ? bit : 8;
        RgbColorSpace? color = TryString(options?["colorSpace"], out string? colorName)
            ? ParseColorSpace(colorName, out _)
            : RgbColorSpace.Srgb;
        bool all = TryBool(options?["allImages"], out bool allValue) && allValue;
        int quality = TryInt(options?["quality"], out int qualityValue) ? qualityValue : 90;
        bool lossless = TryBool(options?["lossless"], out bool losslessValue) && losslessValue;

        bool develop = TryBool(options?["xmpDevelop"], out bool developValue)
            ? developValue
            : _startupDngOptions.ApplyXmpDevelop;
        double exposure = TryDouble(options?["exposure"], out double exposureValue)
            ? exposureValue
            : _startupDngOptions.Exposure;
        bool recover = TryBool(options?["recoverHighlights"], out bool recoverValue)
            ? recoverValue
            : _startupDngOptions.RecoverHighlights;
        bool linear = TryBool(options?["linearNegativeExposure"], out bool linearValue)
            ? linearValue
            : _startupDngOptions.LinearNegativeExposure;
        var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        if (_startupDngOptions.Overrides is not null)
        {
            foreach ((string name, string value) in _startupDngOptions.Overrides)
            {
                overrides[name] = value;
            }
        }
        if (options?["set"] is JsonObject setObject)
        {
            foreach ((string name, JsonNode? value) in setObject)
            {
                if (value is not null)
                {
                    if (TryString(value, out string? text)) overrides[name] = text!;
                    else if (value is JsonValue number && number.TryGetValue<double>(out double numeric))
                        overrides[name] = numeric.ToString(CultureInfo.InvariantCulture);
                }
            }
        }
        if (options?["set"] is JsonArray setArray)
        {
            foreach (JsonNode? item in setArray)
            {
                if (TryString(item, out string? setting)
                    && CameraRawSet.TryParse(setting!, out string name, out string value, out _))
                {
                    overrides[name] = value;
                }
            }
        }
        var lookDirs = new List<string>();
        if (_startupDngOptions.LookDirectories is not null)
        {
            lookDirs.AddRange(_startupDngOptions.LookDirectories);
        }
        if (options?["lookDirs"] is JsonArray dirs)
        {
            foreach (JsonNode? dir in dirs)
            {
                if (TryString(dir, out string? path)) lookDirs.Add(path!);
            }
        }

        var dng = new DngDecodeOptions(
            ApplyXmpDevelop: develop || overrides.Count > 0 || lookDirs.Count > 0,
            Exposure: exposure,
            RecoverHighlights: recover,
            LinearNegativeExposure: linear,
            Overrides: overrides.Count == 0 ? null : overrides,
            LookDirectories: lookDirs.Count == 0 ? null : lookDirs);
        return new ParsedOptions(format, bitDepth, color, all, quality, lossless, dng);
    }

    private static bool TryString(JsonNode? node, out string? value)
    {
        value = null;
        return node is JsonValue json && json.TryGetValue<string>(out value);
    }

    private static bool TryInt(JsonNode? node, out int value)
    {
        value = 0;
        return node is JsonValue json && json.TryGetValue<int>(out value);
    }

    private static bool TryBool(JsonNode? node, out bool value)
    {
        value = false;
        return node is JsonValue json && json.TryGetValue<bool>(out value);
    }

    private static bool TryDouble(JsonNode? node, out double value)
    {
        value = 0;
        return node is JsonValue json && json.TryGetValue<double>(out value);
    }

    private static RgbColorSpace? ParseColorSpace(string? name, out bool valid)
    {
        valid = true;
        switch (name?.ToLowerInvariant())
        {
            case null:
            case "srgb": return RgbColorSpace.Srgb;
            case "p3": return RgbColorSpace.DisplayP3;
            case "adobergb": return RgbColorSpace.AdobeRgb;
            case "prophoto": return RgbColorSpace.ProPhotoRgb;
            case "rec2020": return RgbColorSpace.Rec2020;
            case "source": return null;
            default:
                valid = false;
                return RgbColorSpace.Srgb;
        }
    }

    private static string ColorSpaceName(RgbColorSpace space) => space switch
    {
        RgbColorSpace.Srgb => "srgb",
        RgbColorSpace.DisplayP3 => "p3",
        RgbColorSpace.AdobeRgb => "adobergb",
        RgbColorSpace.ProPhotoRgb => "prophoto",
        RgbColorSpace.Rec2020 => "rec2020",
        _ => "srgb"
    };

    private static bool TryParse(string line, out JsonObject? request, out JsonObject? invalid)
    {
        request = null;
        invalid = null;
        try
        {
            JsonNode? node = JsonNode.Parse(line);
            if (node is not JsonObject obj)
            {
                invalid = Failure(nullId: true, "invalid-json", "The line must be a JSON object.");
                return false;
            }
            request = obj;
            return true;
        }
        catch (JsonException ex)
        {
            invalid = Failure(nullId: true, "invalid-json", ex.Message);
            return false;
        }
    }

    private static JsonObject Failure(bool nullId, string code, string message)
    {
        var result = new JsonObject
        {
            ["id"] = null,
            ["ok"] = false,
            ["error"] = code,
            ["message"] = message
        };
        return result;
    }

    private static bool TryValidateConvert(JsonObject request, out string? error)
    {
        error = null;
        if (request["id"] is null)
        {
            error = "id is required.";
            return false;
        }
        if (request["input"] is not JsonValue input
            || !input.TryGetValue<string>(out _))
        {
            error = "input must be a string.";
            return false;
        }
        if (request["output"] is not JsonValue output
            || !output.TryGetValue<string>(out _))
        {
            error = "output must be a string.";
            return false;
        }
        if (request["options"] is JsonNode optionNode && optionNode is not JsonObject)
        {
            error = "options must be a JSON object.";
            return false;
        }
        var options = request["options"] as JsonObject;
        if (options is not null)
        {
            if (options["format"] is JsonNode format && (format is not JsonValue formatValue
                || !formatValue.TryGetValue<string>(out _)))
            {
                error = "options.format must be a string.";
                return false;
            }
            if (options["bitDepth"] is JsonValue depth
                && (!depth.TryGetValue<int>(out int n) || n is not (8 or 16)))
            {
                error = "options.bitDepth must be 8 or 16.";
                return false;
            }
            else if (options["bitDepth"] is not null && options["bitDepth"] is not JsonValue)
            {
                error = "options.bitDepth must be 8 or 16.";
                return false;
            }
            if (options["colorSpace"] is JsonValue space
                && space.TryGetValue<string>(out string? name))
            {
                ParseColorSpace(name, out bool valid);
                if (!valid)
                {
                    error = "options.colorSpace is unknown.";
                    return false;
                }
            }
            else if (options["colorSpace"] is not null)
            {
                error = "options.colorSpace is unknown.";
                return false;
            }
            if (options["allImages"] is JsonValue all && !all.TryGetValue<bool>(out _))
            {
                error = "options.allImages must be a boolean.";
                return false;
            }
            else if (options["allImages"] is not null && options["allImages"] is not JsonValue)
            {
                error = "options.allImages must be a boolean.";
                return false;
            }
            if (options["quality"] is JsonValue quality
                && (!quality.TryGetValue<int>(out int q) || q is < 1 or > 100))
            {
                error = "options.quality must be from 1 to 100.";
                return false;
            }
            else if (options["quality"] is not null && options["quality"] is not JsonValue)
            {
                error = "options.quality must be from 1 to 100.";
                return false;
            }
            if (options["lossless"] is JsonNode lossless && (lossless is not JsonValue losslessValue
                || !losslessValue.TryGetValue<bool>(out _)))
            {
                error = "options.lossless must be a boolean.";
                return false;
            }
            if (options["exposure"] is JsonValue exposure
                && (!exposure.TryGetValue<double>(out double stops)
                    || !double.IsFinite(stops)
                    || stops is < -10 or > 10))
            {
                error = "options.exposure must be a finite number from -10 to 10.";
                return false;
            }
            else if (options["exposure"] is not null && options["exposure"] is not JsonValue)
            {
                error = "options.exposure must be a finite number from -10 to 10.";
                return false;
            }
            foreach (string boolName in new[] { "xmpDevelop", "recoverHighlights", "linearNegativeExposure" })
            {
                if (options[boolName] is JsonNode boolNode
                    && (boolNode is not JsonValue boolValue || !boolValue.TryGetValue<bool>(out _)))
                {
                    error = $"options.{boolName} must be a boolean.";
                    return false;
                }
            }
            if (options["set"] is JsonNode set && set is not JsonObject and not JsonArray)
            {
                error = "options.set must be an object or an array of Name=value strings.";
                return false;
            }
            if (options["set"] is JsonArray setArray)
            {
                foreach (JsonNode? item in setArray)
                {
                    if (item is not JsonValue setValue
                        || !setValue.TryGetValue<string>(out string? setting)
                        || !CameraRawSet.TryParse(setting, out _, out _, out _))
                    {
                        error = "options.set entries must be valid Name=value strings.";
                        return false;
                    }
                }
            }
            if (options["set"] is JsonObject setObject)
            {
                foreach ((string _, JsonNode? value) in setObject)
                {
                    if (value is not JsonValue setValue
                        || (!setValue.TryGetValue<string>(out _) && !setValue.TryGetValue<double>(out _)))
                    {
                        error = "options.set values must be strings or numbers.";
                        return false;
                    }
                }
            }
            if (options["lookDirs"] is JsonNode dirs && dirs is not JsonArray)
            {
                error = "options.lookDirs must be an array.";
                return false;
            }
            if (options["lookDirs"] is JsonArray lookDirs)
            {
                foreach (JsonNode? dir in lookDirs)
                {
                    if (dir is not JsonValue dirValue || !dirValue.TryGetValue<string>(out _))
                    {
                        error = "options.lookDirs entries must be strings.";
                        return false;
                    }
                }
            }
        }
        return true;
    }

    private static string? RequestIdText(JsonObject request)
    {
        JsonNode? id = request["id"];
        if (id is null) return null;
        if (id is JsonValue value)
        {
            if (value.TryGetValue<string>(out string? text)) return text;
            if (value.TryGetValue<int>(out int number)) return number.ToString(CultureInfo.InvariantCulture);
            if (value.TryGetValue<long>(out long large)) return large.ToString(CultureInfo.InvariantCulture);
        }
        return id.ToJsonString();
    }

    private static void WriteLine(JsonNode node)
    {
        lock (OutputLock)
        {
            Console.Out.WriteLine(node.ToJsonString(new JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }));
        }
    }
}
