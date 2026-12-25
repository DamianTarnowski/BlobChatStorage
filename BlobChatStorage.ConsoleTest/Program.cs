using System.Globalization;
using System.Text.Json;
using BlobChatStorage.Core.Models;

// A local, reproducible calculation. This command never opens a file or contacts the API.
if (args is ["-h" or "--help"])
{
    Console.WriteLine("Podaj liczbę bajtów, rozmiar części i odebrane numery od zera.");
    Console.WriteLine("Przykład  7 3 2 0 2       Wynik  4 z 7 B, brakuje części 1.");
    Console.WriteLine("Dodaj --json na początku, aby otrzymać wynik do dalszej obróbki.");
    return 0;
}

bool json = args is ["--json", ..];
string[] values = json ? args[1..] : args;
if (values.Length == 0) values = ["7", "3", "2"];

if (values.Length < 2 ||
    !long.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes) ||
    !long.TryParse(values[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var chunk))
    return Refuse("arguments", "Podaj rozmiar pliku i części w bajtach. Użyj --help, aby zobaczyć przykład.");

var result = TransferPlan.Create(bytes, chunk);
if (result is TransferRefusal refusal) return Refuse(refusal.Code, refusal.Message);
if (result is not TransferPlan plan) return Refuse("plan", "Nie udało się podzielić pliku.");

HashSet<int> receipts = [];
foreach (var value in values.AsSpan(2))
{
    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ||
        index < 0 || index >= plan.Count)
        return Refuse("receipt", $"Numer części musi mieścić się w zakresie 0–{plan.Count - 1}.");
    receipts.Add(index);
}

var progress = plan.Measure(receipts);
if (json)
{
    Console.WriteLine(JsonSerializer.Serialize(progress, JsonSerializerOptions.Web));
}
else
{
    var percent = progress.Percent.ToString("0.#", CultureInfo.InvariantCulture).Replace('.', ',');
    Console.WriteLine($"Odebrano {progress.UploadedBytes} z {bytes} B ({percent}%).");
    Console.WriteLine($"Potwierdzono {progress.UploadedChunks.Length} z {plan.Count} części.");
    Console.WriteLine(progress.Complete ? "Wszystkie części dotarły." :
        $"Pierwsza brakująca część ma numer {progress.MissingChunks[0]} i rozmiar {plan.SizeOf(progress.MissingChunks[0])} B.");
}
return 0;

int Refuse(string code, string message)
{
    Console.Error.WriteLine(json
        ? JsonSerializer.Serialize(new TransferRefusal(code, message), JsonSerializerOptions.Web)
        : message);
    return 2;
}
