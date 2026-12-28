using System.Diagnostics;

// "<in> <out>", with a real input: copies it, as heif-dec would write the decoded image. The test gives the
// image to be "decoded" as the input.
if (args is [var input, var output] && new FileInfo(input).Length > 1)
{
    File.Copy(input, output);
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
