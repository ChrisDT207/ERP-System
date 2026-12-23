using System.Diagnostics;

// Double-click starter: runs the published web app from the "app" folder next to this file
// and opens it in the browser. Closing the window stops the app. Built by build-exe.cmd.

const string address = "http://localhost:5180";
Console.Title = "ERP";

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

if (await IsErpRunningAsync())
{
    OpenBrowser();
    return 0;
}

var folder = Path.Combine(AppContext.BaseDirectory, "app");
var server = Path.Combine(folder, "Erp.Web.exe");
if (!File.Exists(server)) return Fail("The \"app\" folder is missing. Run build-exe.cmd to create it.");

var start = new ProcessStartInfo(server) { WorkingDirectory = folder, UseShellExecute = false };
start.Environment["ASPNETCORE_ENVIRONMENT"] = "Local";
start.Environment["ASPNETCORE_URLS"] = address;
start.Environment["Erp__MigrateOnStartup"] = "true";
start.Environment["Erp__SeedDemoData"] = "true";

Console.WriteLine("Starting ERP. The first start can take a minute while the database and demo data are created...");
using var process = Process.Start(start)!;
Console.CancelKeyPress += (_, e) => e.Cancel = true; // Let the app shut down first; it gets Ctrl+C too.

var deadline = DateTime.UtcNow.AddMinutes(2);
while (!await IsErpRunningAsync())
{
    if (process.HasExited) return Fail("ERP could not start. The message above says why.");
    if (DateTime.UtcNow > deadline)
    {
        process.Kill(entireProcessTree: true);
        return Fail("ERP did not answer within two minutes.");
    }
    await Task.Delay(300);
}

OpenBrowser();
Console.WriteLine($"\nERP is running at {address}\nKeep this window open while you use it. Close it to stop ERP.\n");
await process.WaitForExitAsync();
return 0;

async Task<bool> IsErpRunningAsync()
{
    try
    {
        return (await http.GetStringAsync(address + "/account/login")).Contains("ERP</title>");
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
    {
        return false;
    }
}

static void OpenBrowser() => Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });

static int Fail(string message)
{
    Console.WriteLine($"\n{message}\nPress Enter to close.");
    Console.ReadLine();
    return 1;
}
