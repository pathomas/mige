using System.Diagnostics;
using System.Text;

// A tool that hangs ends itself after this long, so that it never outlives its test by long.
TimeSpan hang = TimeSpan.FromSeconds(20);

// Adds a line to a file that several runs can write at once.
static void Append(string path, string line)
{
    while (true)
    {
        try
        {
            // Not AppendAllLines: outside Windows its lock lets two runs in at once, and one line overwrites the other.
            using var file = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None));
            file.WriteLine(line);
            return;
        }
        catch (IOException) // another run is writing its line
        {
            Thread.Sleep(5);
        }
    }
}

// The child of a hanging tool: it only keeps the pipes it was given open.
if (args is ["hold-pipes"])
{
    Thread.Sleep(hang);
    return 0;
}

// With MIGE_TEST_TOOL_LOG, stands in for a tool that works: adds its arguments to that file, one line per run, and
// copies the input to the output. The test gives the image to be "decoded", or gets back the one to be "encoded".
if (Environment.GetEnvironmentVariable("MIGE_TEST_TOOL_LOG") is { Length: > 0 } log)
{
    Append(log, string.Join('|', args));

    string? mode = Environment.GetEnvironmentVariable("MIGE_TEST_TOOL_MODE");
    if ((mode is "old" or "old-images") && args[0].StartsWith("--"))
    {
        // As heif-dec's option parser: the option's name, then the help, and success without an output file.
        Console.Error.WriteLine($"heif-dec: illegal option -- {args[0][2..]}");
        return 0;
    }

    // The first run works as "images", a later one hangs.
    if (mode == "hang-second") mode = File.ReadAllLines(log).Length == 1 ? "images" : "hang";

    // For these modes the process ids, the tool's and then its child's, go to a file beside the log.
    if (mode is "hang" or "hang-with-child" or "leave-child" or "bad-output" or "bad-error")
    {
        var ids = new List<int> { Environment.ProcessId };
        if (mode is "hang-with-child" or "leave-child")
        {
            using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["hold-pipes"]) { UseShellExecute = false })!;
            ids.Add(child.Id);
        }

        Append(log + ".ids", string.Join(Environment.NewLine, ids));
        if (mode is "bad-output" or "bad-error")
        {
            // A byte that UTF-8 does not have.
            using var pipe = mode == "bad-output" ? Console.OpenStandardOutput() : Console.OpenStandardError();
            pipe.Write([(byte)'x', 0xFF, (byte)'x']);
            pipe.Flush();
        }

        if (mode != "leave-child") Thread.Sleep(hang);
        return 0;
    }

    // "dcraw_emu -w [-6] -Z <out> <in>"; cjpegli and cjxl start with "<in> <out>", the other tools end in it.
    var (input, output) = args switch
    {
        ["-w", .., "-Z", var rawOutput, var rawInput] => (rawInput, rawOutput),
        [var first, var second, ['-', ..], ..] when !first.StartsWith('-') => (first, second),
        _ => (args[^2], args[^1]),
    };
    if (mode == "fail")
    {
        File.WriteAllText(Path.ChangeExtension(output, ".part"), "");
        Console.Error.WriteLine("Could not read the file");
        return 1;
    }

    if (mode == "several")
    {
        // As heif-dec for a file with two images, one of them with a depth image: numbered files, and exit code 0.
        string stem = output[..^Path.GetExtension(output).Length];
        foreach (string end in new[] { "-1.png", "-1-depth.png", "-2.png" }) File.Copy(input, stem + end);
        Console.WriteLine("File contains 2 images");
        return 0;
    }

    if (mode is "images" or "old-images" or "main-is-thumbnail" or "cut-off-image" or "lost-image")
    {
        // As heif-dec for a file whose image items carry their PNG, in base64, as their name: one file per item that is
        // not hidden, by their ids, numbered when there are several. It stops at an image it cannot decode, here one without a name.
        var byId = new SortedDictionary<uint, string>();
        foreach (string item in Encoding.Latin1.GetString(File.ReadAllBytes(input)).Split("infe").Skip(1))
        {
            // Version and flags, id (2 bytes in version 2, else 4), protection index, type, name.
            int idEnd = item[0] == 2 ? 6 : 8;
            string type = item[(idEnd + 2)..];
            if ((item[3] & 1) != 0 || !(type.StartsWith("hvc1") || type.StartsWith("grid"))) continue;
            byId.Add(item[4..idEnd].Aggregate(0u, (id, digit) => id << 8 | digit), type[4..type.IndexOf('\0')]);
        }

        List<string> images = [.. byId.Values];

        if (mode == "main-is-thumbnail" && images.Count == 1)
        {
            Console.Error.WriteLine("File doesn't contain any images");
            return 1;
        }

        Console.WriteLine($"File contains {images.Count} image{(images.Count > 1 ? "s" : "")}");
        for (int i = 0; i < images.Count; i++)
        {
            if (mode == "lost-image" && i == 1) continue;

            if (images[i] == "")
            {
                Console.Error.WriteLine($"Could not decode image {i + 1} of {images.Count}");
                return 1;
            }

            string name = images.Count == 1 ? output : $"{Path.ChangeExtension(output, null)}-{i + 1}.png";
            byte[] png = Convert.FromBase64String(images[i]);
            if (mode == "cut-off-image" && i == 1)
            {
                // As on a full disk: heif-dec leaves what it has written, and goes on. The end of the PNG is missing.
                Console.Error.WriteLine("could not write image");
                png = png[..^20];
            }

            File.WriteAllBytes(name, png);
        }

        return 0;
    }

    File.Copy(input, output);

    // An encoder that is given a colour profile puts it into its file. Here it goes to the end.
    const string profileKey = "icc_pathname=";
    string? profile = args.FirstOrDefault(a => a.StartsWith(profileKey))?[profileKey.Length..];
    if (Array.IndexOf(args, "--icc") is >= 0 and var at) profile = args[at + 1];
    if (profile is not null) File.AppendAllBytes(output, File.ReadAllBytes(profile));
    return 0;
}

// Otherwise: takes any arguments, writes more than a pipe holds (4 KB on Windows, 64 KB on Linux) to the normal output
// and then to the error output, and fails with exit code 3.

// A caller that does not read both leaves this process blocked in a write: it then ends itself, so that
// neither it nor the caller outlives the test.
using var watchdog = new Timer(_ => Process.GetCurrentProcess().Kill(), null, TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);

string line = new('.', 1023);
for (int i = 0; i < 1024; i++) Console.Out.WriteLine(line);
for (int i = 0; i < 1024; i++) Console.Error.WriteLine(line);
Console.Error.WriteLine("last error line");
return 3;
