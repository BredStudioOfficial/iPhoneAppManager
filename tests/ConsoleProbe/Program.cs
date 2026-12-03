// Test-only executable. It never ships with the application.
if (args.Contains("info")) return 9; // A redundant auth-info process must not be needed.
if (Console.IsInputRedirected) return 4;
Console.Write("Enter password: ");
var value = new System.Text.StringBuilder();
while (true) { var key = Console.ReadKey(true); if (key.Key == ConsoleKey.Enter) break; value.Append(key.KeyChar); }
if (value.ToString() != "test-value") return 3;
Console.Write("Enter 2FA code: ");
var code = Console.ReadLine();
if (code != "test-value") return 5;
if (args.Contains("login")) {
    var folder=Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE")!, ".ipatool");
    Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,"account"),"fixture-session");
}
Console.WriteLine("{\"success\":true,\"storefront\":\"TR\",\"email\":\"private@example.invalid\",\"name\":\"test-value\"}");
return 0;
