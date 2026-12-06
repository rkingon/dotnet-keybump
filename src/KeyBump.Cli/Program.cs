using KeyBump;

// LF on every platform: workflows read this output line by line.
Console.Out.NewLine = "\n";
Console.Error.NewLine = "\n";
return await CliApp.RunAsync(args, Console.Out, Console.Error, Environment.CurrentDirectory).ConfigureAwait(false);
