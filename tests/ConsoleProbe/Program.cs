// Test-only executable. It never ships with the application.
if (Console.IsInputRedirected) return 4;
Console.Write("Enter password: ");
var value = new System.Text.StringBuilder();
while (true) { var key = Console.ReadKey(true); if (key.Key == ConsoleKey.Enter) break; value.Append(key.KeyChar); }
if (value.ToString() != "test-value") return 3;
Console.Write("Enter 2FA code: ");
var code = Console.ReadLine();
return code == "test-value" ? 0 : 5;
