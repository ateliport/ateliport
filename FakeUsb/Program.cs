using System.Net;
using System.Net.Sockets;

// Hands its arguments to the test that made this copy and says what the test answers: the exit code (4 bytes),
// then the output. The test's port is in a file beside the program.
var port = int.Parse(File.ReadAllText(Environment.ProcessPath + ".port"));
using var test = new TcpClient();
test.Connect(IPAddress.Loopback, port);
using var line = test.GetStream();
using (var ask = new BinaryWriter(line, System.Text.Encoding.UTF8, leaveOpen: true))
{
    ask.Write(Environment.ProcessId);
    ask.Write(Path.GetFileNameWithoutExtension(Environment.ProcessPath!));
    ask.Write(string.Join('\n', args));
}
var code = new byte[4];
line.ReadExactly(code);
using (var output = Console.OpenStandardOutput()) line.CopyTo(output);
return BitConverter.ToInt32(code);
