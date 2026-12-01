using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;

partial class VapePet
{
    sealed record CurrencyValues(decimal USD, decimal EUR, decimal? CNY);
    sealed record CurrencyCache(DateTimeOffset ReceivedAt, CurrencyValues Current, CurrencyValues Previous);
    static string CurrencyCachePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VapePet_rates.json");
    static readonly int[] CurrencyRetryMinutes = { 1, 5, 15 };
    CurrencyCache currency;
    Task<bool> currencyRefresh;
    DateTimeOffset nextCurrencyAttempt, lastCurrencyNotice;
    int currencyFailures;
    bool currencyLoaded, currencyUnavailable;

    static CurrencyCache LoadCurrencyCache(string path)
    {
        try { return JsonSerializer.Deserialize<CurrencyCache>(File.ReadAllText(path)); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (JsonException) { return null; }
    }

    static void SaveCurrencyCache(string path, CurrencyCache value)
    {
        try
        {
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(value));
            File.Move(temp, path, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    void EnsureCurrencyCache()
    {
        if (currencyLoaded) return;
        currencyLoaded = true;
        currency = LoadCurrencyCache(CurrencyCachePath);
        if (currency != null) nextCurrencyAttempt = currency.ReceivedAt.AddMinutes(30);
        if (currency == null)
        {
            try
            {
                string legacy = Path.ChangeExtension(CurrencyCachePath, ".txt");
                var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(legacy),
                    @"\$\s*([\d,]+)[↑↓]?\s*€\s*([\d,]+)");
                var culture = CultureInfo.GetCultureInfo("ru-RU");
                if (match.Success && decimal.TryParse(match.Groups[1].Value, NumberStyles.Number, culture, out var usd) &&
                    decimal.TryParse(match.Groups[2].Value, NumberStyles.Number, culture, out var eur) && usd > 0 && eur > 0)
                    currency = new CurrencyCache(File.GetLastWriteTimeUtc(legacy), new CurrencyValues(usd, eur, null), null);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static CurrencyValues ReadCurrency(string body, int source)
    {
        decimal usd, eur;
        decimal? cny;
        if (source == 1)
        {
            var xml = XDocument.Parse(body);
            var values = xml.Descendants("Valute").ToDictionary(node => (string)node.Element("CharCode"));
            decimal? Find(string code) => values.TryGetValue(code, out var node)
                ? decimal.Parse(((string)node.Element("Value")).Replace(',', '.'), CultureInfo.InvariantCulture) /
                    decimal.Parse((string)node.Element("Nominal"), CultureInfo.InvariantCulture) : null;
            usd = Find("USD") ?? 0; eur = Find("EUR") ?? 0; cny = Find("CNY");
        }
        else
        {
            using var json = JsonDocument.Parse(body);
            if (source == 0)
            {
                var valute = json.RootElement.GetProperty("Valute");
                decimal? Find(string code) => valute.TryGetProperty(code, out var node)
                    ? node.GetProperty("Value").GetDecimal() / node.GetProperty("Nominal").GetDecimal() : null;
                usd = Find("USD") ?? 0; eur = Find("EUR") ?? 0; cny = Find("CNY");
            }
            else
            {
                var values = json.RootElement.EnumerateArray().ToDictionary(
                    node => node.GetProperty("quote").GetString(), node => node.GetProperty("rate").GetDecimal());
                decimal? Find(string code) => values.TryGetValue(code, out decimal rate) && rate > 0 ? 1 / rate : null;
                usd = Find("USD") ?? 0; eur = Find("EUR") ?? 0; cny = Find("CNY");
            }
        }
        if (usd <= 0 || eur <= 0) throw new FormatException("USD/EUR missing or invalid");
        return new CurrencyValues(usd, eur, cny > 0 ? cny : null);
    }

    async Task<CurrencyValues> FetchCurrency()
    {
        string[] sources = {
            "https://www.cbr-xml-daily.ru/daily_json.js",
            "https://www.cbr.ru/scripts/XML_daily.asp",
            "https://api.frankfurter.dev/v2/rates?base=RUB&quotes=USD,EUR,CNY"
        };
        for (int i = 0; i < sources.Length; i++)
        {
            CurrencyValues value = null;
            int source = i;
            await ProbeHttp(sources[i], 5000, true, body => value = ReadCurrency(body, source)).ConfigureAwait(false);
            if (value != null) return value;
        }
        return null;
    }

    Task<bool> RequestCurrency(bool force)
    {
        EnsureCurrencyCache();
        if (currencyRefresh is { IsCompleted: false }) return currencyRefresh;
        if (!force && DateTimeOffset.Now < nextCurrencyAttempt) return Task.FromResult(currency != null);
        return currencyRefresh = RefreshCurrency();
    }

    async Task<bool> RefreshCurrency()
    {
        var value = await Task.Run(FetchCurrency);
        var now = DateTimeOffset.Now;
        currencyUnavailable = value == null;
        if (value != null)
        {
            var previous = currency?.Current;
            if (previous == value) previous = currency.Previous;
            var updated = new CurrencyCache(now, value, previous);
            currency = updated;
            currencyFailures = 0;
            nextCurrencyAttempt = now.AddMinutes(30);
            _ = Task.Run(() => SaveCurrencyCache(CurrencyCachePath, updated));
        }
        else
        {
            int index = Math.Min(currencyFailures++, CurrencyRetryMinutes.Length - 1);
            nextCurrencyAttempt = now.AddMinutes(CurrencyRetryMinutes[index]);
        }
        HudChanged();
        infoFloat?.Invalidate();
        BigRender();
        return value != null;
    }

    static string CurrencyLabel(decimal value, decimal? previous)
    {
        decimal delta = previous.HasValue ? value - previous.Value : 0;
        string arrow = delta > .005m ? "↑" : delta < -.005m ? "↓" : "";
        return value.ToString("0.00", CultureInfo.GetCultureInfo("ru-RU")) + arrow;
    }

    bool CurrencyStale => currency != null && DateTimeOffset.Now - currency.ReceivedAt >= TimeSpan.FromHours(2);

    string CurrencyLine(bool includeYuan)
    {
        if (currency == null)
            return currencyUnavailable ? "Курс сейчас недоступен" :
                currencyRefresh is { IsCompleted: false } ? "Курс: обновляю…" : "Курс: нет данных";
        var current = currency.Current;
        var previous = currency.Previous;
        string line = "$ " + CurrencyLabel(current.USD, previous?.USD) + "  € " + CurrencyLabel(current.EUR, previous?.EUR);
        if (includeYuan && current.CNY.HasValue) line += "  ¥ " + CurrencyLabel(current.CNY.Value, previous?.CNY);
        return line + (CurrencyStale ? "  ⚠ " : "  · ") + currency.ReceivedAt.ToLocalTime().ToString("HH:mm");
    }

    async void ShowRates()
    {
        var request = RequestCurrency(true);
        infoFloat?.RefreshContent();
        BigRender();
        bool ok = await request;
        if (ok) Say(CurrencyLine(true), me.X, CatTop(me) - U(1), 'G');
        else if (DateTimeOffset.Now - lastCurrencyNotice >= TimeSpan.FromHours(1))
        {
            lastCurrencyNotice = DateTimeOffset.Now;
            Say("Курс сейчас недоступен", me.X, CatTop(me) - U(1), 'U');
        }
    }
}
