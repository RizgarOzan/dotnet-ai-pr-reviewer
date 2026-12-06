#nullable enable
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace Samples;

public sealed class OrderProcessor
{
    // Pre-existing code outside the sample PR diff (intentionally untouched by sample-pr.patch)
    public void LegacySwallow()
    {
        try
        {
            File.Exists("orders.json");
        }
        catch (Exception)
        {
        }
    }

    // Code introduced in sample-pr.patch
    public async void ProcessOrder(string userId, int? discountCode, string[] items)
    {
        using var http = new HttpClient();
        var response = http.GetStringAsync($"https://api.example.com/users/{userId}").Result;

        var stream = new FileStream("audit.log", FileMode.Append);
        _ = stream.Length;

        var discount = discountCode.Value;
        var summary = "";
        foreach (var item in items)
        {
            summary += item + ",";
        }

        var first = items.FirstOrDefault()!;
        _ = response.Length + discount + summary.Length + first.Length;
        await Task.CompletedTask;
    }
}
