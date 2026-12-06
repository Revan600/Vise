using System.Text;
using Vise.Cli;

// Output read by a program (a pipe, a file) is UTF-8 whatever the console's code page; a console keeps its own.
var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
if (Console.IsOutputRedirected)
{
    Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
}

if (Console.IsErrorRedirected)
{
    Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
}

return await CliApplication.Create().Parse(args).InvokeAsync();
