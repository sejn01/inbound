using ClosedXML.Excel;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

var apiKey = builder.Configuration["ServerOptions:ApiKey"];
if (string.IsNullOrWhiteSpace(apiKey))
{
    throw new InvalidOperationException("ServerOptions:ApiKey nije postavljen. Podesi ga u appsettings.Development.json ili kroz environment variable.");
}

var excelPath = builder.Configuration["ServerOptions:ExcelPath"] ?? "Data/records.xlsx";
var absoluteExcelPath = Path.Combine(builder.Environment.ContentRootPath, excelPath);

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(builder.Configuration.GetValue("ServerOptions:Port", 8080));
});

builder.Services.AddSingleton(new ExcelAppendService(absoluteExcelPath));

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        var suppliedKey = context.Request.Headers["X-API-Key"].FirstOrDefault();
        if (!string.Equals(suppliedKey, apiKey, StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "Neispravan ili nedostajući X-API-Key." });
            return;
        }
    }

    await next();
});

app.MapPost("/api/records", async (HttpRequest request, ExcelAppendService excel) =>
{
    JsonElement payload;

    try
    {
        payload = await JsonSerializer.DeserializeAsync<JsonElement>(request.Body,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }
    catch (JsonException)
    {
        return Results.BadRequest(new { error = "Telo zahteva mora biti ispravan JSON." });
    }

    if (payload.ValueKind is not JsonValueKind.Object)
    {
        return Results.BadRequest(new { error = "JSON telo mora biti objekat sa poljima." });
    }

    var addedRow = await excel.AppendAsync(payload);

    if (addedRow < 0)
    {
        return Results.Conflict(new { error = "Broj pošiljke već postoji u tabeli." });
    }

    return Results.Ok(new
    {
        success = true,
        row = addedRow,
        excelFile = Path.GetFileName(excel.Path)
    });
});

app.MapPost("/api/status", (ExcelAppendService excel) => Results.Ok(new
{
    status = "online",
    excelFile = Path.GetFileName(excel.Path),
    rowCount = excel.GetDataRowCount(),
    timestamp = DateTimeOffset.UtcNow
}));

app.MapPost("/api/records/download", async (ExcelAppendService excel) =>
{
    var fileBytes = await excel.ReadSnapshotAsync();
    return Results.File(fileBytes,
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "records.xlsx");
});

app.MapPost("/api/records/clear", async (ExcelAppendService excel) =>
{
    await excel.ClearAsync();
    return Results.Ok(new { success = true, message = "Excel tabela je obrisana i resetovana." });
});

app.MapPost("/api/records/list", (ExcelAppendService excel) => Results.Ok(excel.GetRows()));

app.MapPost("/api/records/{row:int}", async (int row, HttpRequest request, ExcelAppendService excel) =>
{
    JsonElement payload;

    try
    {
        payload = await JsonSerializer.DeserializeAsync<JsonElement>(request.Body,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }
    catch (JsonException)
    {
        return Results.BadRequest(new { error = "Telo zahteva mora biti ispravan JSON." });
    }

    if (payload.ValueKind is not JsonValueKind.Object)
    {
        return Results.BadRequest(new { error = "JSON telo mora biti objekat sa poljima." });
    }

    var updated = await excel.UpdateAsync(row, payload);
    return updated
        ? Results.Ok(new { success = true, row, excelFile = Path.GetFileName(excel.Path) })
        : Results.Conflict(new { error = "Broj pošiljke već postoji u tabeli ili red nije pronađen." });
});

app.MapPost("/api/records/{row:int}/delete", async (int row, ExcelAppendService excel) =>
{
    var deleted = await excel.DeleteAsync(row);
    return deleted
        ? Results.Ok(new { success = true, row, message = "Pošiljka je obrisana." })
        : Results.NotFound(new { error = "Red pošiljke nije pronađen." });
});

app.Run();

public sealed class ExcelAppendService
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ExcelAppendService(string path)
    {
        Path = path;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path) ?? ".");
        EnsureWorkbook();
    }

    public string Path { get; }

    private void EnsureWorkbook()
    {
        if (File.Exists(Path))
        {
            RemoveLegacyReceivedColumn();
            return;
        }

        using var workbook = new XLWorkbook();
        workbook.Worksheets.Add("Records");
        workbook.SaveAs(Path);
    }

    private void RemoveLegacyReceivedColumn()
    {
        using var workbook = new XLWorkbook(Path);
        var worksheet = workbook.Worksheets.FirstOrDefault(x => x.Name == "Records");
        if (worksheet == null)
        {
            return;
        }

        var lastColumn = worksheet.LastColumnUsed()?.ColumnNumber() ?? 0;
        for (var column = 1; column <= lastColumn; column++)
        {
            if (string.Equals(worksheet.Cell(1, column).GetString(), "Primljeno UTC", StringComparison.OrdinalIgnoreCase))
            {
                worksheet.Column(column).Delete();
                break;
            }
        }

        worksheet.Row(1).Style.Font.Bold = true;
        worksheet.Row(1).Style.Fill.BackgroundColor = XLColor.LightGray;
        workbook.SaveAs(Path);
    }

    public int GetDataRowCount()
    {
        if (!File.Exists(Path))
        {
            return 0;
        }

        using var workbook = new XLWorkbook(Path);
        var worksheet = workbook.Worksheets.FirstOrDefault(x => x.Name == "Records");
        return Math.Max(0, (worksheet?.LastRowUsed()?.RowNumber() ?? 1) - 1);
    }

    public async Task<int> AppendAsync(JsonElement payload)
    {
        await _gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                EnsureWorkbook();

                using var workbook = new XLWorkbook(Path);
                var worksheet = workbook.Worksheets.FirstOrDefault(x => x.Name == "Records")
                    ?? workbook.Worksheets.Add("Records");

                var nextRow = worksheet.LastRowUsed()?.RowNumber() + 1 ?? 2;

                var shipmentNumber = payload.TryGetProperty("Broj posiljke", out var shipmentNumberElement)
                    ? shipmentNumberElement.GetString()?.Trim()
                    : null;

                if (!string.IsNullOrWhiteSpace(shipmentNumber))
                {
                    var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;
                    var lastColumn = worksheet.LastColumnUsed()?.ColumnNumber() ?? 1;
                    var shipmentNumberColumn = 0;

                    for (var column = 1; column <= lastColumn; column++)
                    {
                        if (string.Equals(worksheet.Cell(1, column).GetString(), "Broj posiljke", StringComparison.OrdinalIgnoreCase))
                        {
                            shipmentNumberColumn = column;
                            break;
                        }
                    }

                    if (shipmentNumberColumn > 0)
                    {
                        for (var row = 2; row <= lastRow; row++)
                        {
                            if (string.Equals(worksheet.Cell(row, shipmentNumberColumn).GetString().Trim(), shipmentNumber, StringComparison.OrdinalIgnoreCase))
                            {
                                return -1;
                            }
                        }
                    }
                }

                foreach (var property in payload.EnumerateObject())
                {
                    var existingColumn = FindOrCreateColumn(worksheet, property.Name);
                    worksheet.Cell(nextRow, existingColumn).Value = ConvertJsonValue(property.Value);
                }

                worksheet.Columns().AdjustToContents();
                workbook.SaveAs(Path);
                return nextRow - 1;
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<byte[]> ReadSnapshotAsync()
    {
        await _gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                EnsureWorkbook();
                return File.ReadAllBytes(Path);
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                if (File.Exists(Path))
                {
                    File.Delete(Path);
                }

                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add("Records");
                worksheet.Row(1).Style.Font.Bold = true;
                worksheet.Row(1).Style.Fill.BackgroundColor = XLColor.LightGray;
                workbook.SaveAs(Path);
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    public IEnumerable<object> GetRows()
    {
        if (!File.Exists(Path))
        {
            yield break;
        }

        using var workbook = new XLWorkbook(Path);
        var worksheet = workbook.Worksheets.FirstOrDefault(x => x.Name == "Records");
        if (worksheet == null)
        {
            yield break;
        }

        var rowCount = worksheet.LastRowUsed()?.RowNumber() ?? 0;
        var columnCount = worksheet.LastColumnUsed()?.ColumnNumber() ?? 0;

        for (var row = 2; row <= rowCount; row++)
        {
            var expando = new System.Dynamic.ExpandoObject() as IDictionary<string, Object>;
            expando["row"] = row - 1;
            for (var column = 1; column <= columnCount; column++)
            {
                var header = worksheet.Cell(1, column).GetString();
                expando[header] = GetCellValue(worksheet.Cell(row, column));
            }

            yield return expando;
        }
    }

    private static object GetCellValue(IXLCell cell)
    {
        if (cell.IsEmpty())
        {
            return string.Empty;
        }

        if (cell.DataType == XLDataType.DateTime)
        {
            return cell.GetDateTime().ToString("O");
        }

        return cell.DataType switch
        {
            XLDataType.Number => cell.GetDouble(),
            XLDataType.Boolean => cell.GetBoolean(),
            _ => cell.GetString()
        };
    }

    private static int FindOrCreateColumn(IXLWorksheet worksheet, string name)
    {
        var lastColumn = Math.Max(1, worksheet.LastColumnUsed()?.ColumnNumber() ?? 1);

        for (var column = 1; column <= lastColumn; column++)
        {
            if (string.Equals(worksheet.Cell(1, column).GetString(), name, StringComparison.OrdinalIgnoreCase))
            {
                return column;
            }
        }

        var newColumn = lastColumn + 1;
        var header = worksheet.Cell(1, newColumn);
        header.Value = name;
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.LightGray;
        return newColumn;
    }

    private static XLCellValue ConvertJsonValue(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => string.Empty,
            _ => value.GetRawText()
        };
    }

    public async Task<bool> UpdateAsync(int rowIndex, JsonElement payload)
    {
        await _gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                EnsureWorkbook();

                using var workbook = new XLWorkbook(Path);
                var worksheet = workbook.Worksheets.FirstOrDefault(x => x.Name == "Records")
                    ?? workbook.Worksheets.Add("Records");

                var excelRow = rowIndex + 1;
                var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;
                if (excelRow < 2 || excelRow > lastRow)
                {
                    return false;
                }

                foreach (var property in payload.EnumerateObject())
                {
                    var existingColumn = FindOrCreateColumn(worksheet, property.Name);
                    worksheet.Cell(excelRow, existingColumn).Value = ConvertJsonValue(property.Value);
                }

                if (payload.TryGetProperty("Broj posiljke", out var shipmentNumberElement))
                {
                    var shipmentNumber = shipmentNumberElement.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(shipmentNumber))
                    {
                        var lastColumn = worksheet.LastColumnUsed()?.ColumnNumber() ?? 1;
                        var shipmentNumberColumn = 0;
                        for (var column = 1; column <= lastColumn; column++)
                        {
                            if (string.Equals(worksheet.Cell(1, column).GetString(), "Broj posiljke", StringComparison.OrdinalIgnoreCase))
                            {
                                shipmentNumberColumn = column;
                                break;
                            }
                        }

                        if (shipmentNumberColumn > 0)
                        {
                            var worksheetLastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;
                            for (var row = 2; row <= worksheetLastRow; row++)
                            {
                                if (row != excelRow && string.Equals(worksheet.Cell(row, shipmentNumberColumn).GetString().Trim(), shipmentNumber, StringComparison.OrdinalIgnoreCase))
                                {
                                    return false;
                                }
                            }
                        }
                    }
                }

                worksheet.Columns().AdjustToContents();
                workbook.SaveAs(Path);
                return true;
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> DeleteAsync(int rowIndex)
    {
        await _gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                EnsureWorkbook();

                using var workbook = new XLWorkbook(Path);
                var worksheet = workbook.Worksheets.FirstOrDefault(x => x.Name == "Records")
                    ?? workbook.Worksheets.Add("Records");

                var excelRow = rowIndex + 1;
                var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;
                if (excelRow < 2 || excelRow > lastRow)
                {
                    return false;
                }

                worksheet.Row(excelRow).Delete();
                worksheet.Columns().AdjustToContents();
                workbook.SaveAs(Path);
                return true;
            });
        }
        finally
        {
            _gate.Release();
        }
    }
}
