using Application.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace Application.Controllers
{
    [Authorize]
    public class StockReportController : Controller
    {
        private readonly string _connStr;

        public StockReportController(IConfiguration config)
        {
            _connStr = config.GetConnectionString("DefaultConnection")!;
        }

        // ─────────────────────────────────────────────────────────
        // GET: /StockReport?type=Purchase&from=2025-11-01&to=2025-11-30
        // ─────────────────────────────────────────────────────────
        public async Task<IActionResult> Index(
            string? type = "All",
            DateTime? from = null,
            DateTime? to = null,
            int? productId = null,
            int page = 1,
            int pageSize = 50)
        {
            if (page < 1) page = 1;
            if (pageSize < 10) pageSize = 10;
            if (pageSize > 500) pageSize = 500;

            var filter = new StockReportFilter
            {
                Type = string.IsNullOrWhiteSpace(type) ? "All" : type,
                FromDate = from,
                ToDate = to,
                ProductId = productId,
                Page = page,
                PageSize = pageSize
            };

            var vm = new StockReportViewModel { Filter = filter };

            await using var conn = new SqlConnection(_connStr);
            await conn.OpenAsync();

            // ---- 1. Build WHERE clause (shared for count and rows) ----
            var where = new List<string>();
            var sqlParams = new List<SqlParameter>();

            if (!string.IsNullOrEmpty(filter.Type) && filter.Type != "All")
            {
                where.Add("it.TransactionType = @type");
                sqlParams.Add(new SqlParameter("@type", System.Data.SqlDbType.VarChar, 30) { Value = filter.Type });
            }
            if (filter.FromDate.HasValue)
            {
                where.Add("it.TransactionDate >= @from");
                sqlParams.Add(new SqlParameter("@from", System.Data.SqlDbType.DateTime) { Value = filter.FromDate.Value });
            }
            if (filter.ToDate.HasValue)
            {
                // include whole day — set to end of day
                var toEnd = filter.ToDate.Value.Date.AddDays(1);
                where.Add("it.TransactionDate < @to");
                sqlParams.Add(new SqlParameter("@to", System.Data.SqlDbType.DateTime) { Value = toEnd });
            }
            if (filter.ProductId.HasValue)
            {
                where.Add("it.ProductId = @pid");
                sqlParams.Add(new SqlParameter("@pid", System.Data.SqlDbType.Int) { Value = filter.ProductId.Value });
            }

            var whereSql = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";

            // ---- 2. Count ----
            {
                var sql = "SELECT COUNT(1) FROM InventoryTransactions it " + whereSql;
                await using var cmd = new SqlCommand(sql, conn);
                foreach (var p in sqlParams) cmd.Parameters.Add(new SqlParameter(p.ParameterName, p.SqlDbType) { Value = p.Value });
                vm.TotalCount = (int)(await cmd.ExecuteScalarAsync() ?? 0);
                vm.TotalPages = (int)Math.Ceiling(vm.TotalCount / (double)pageSize);
                if (vm.TotalPages < 1) vm.TotalPages = 1;
            }

            // ---- 3. Totals (In / Out) for the summary header ----
            {
                var sql = "SELECT ISNULL(SUM(it.QuantityIn),0), ISNULL(SUM(it.QuantityOut),0) " +
                          "FROM InventoryTransactions it " + whereSql;
                await using var cmd = new SqlCommand(sql, conn);
                foreach (var p in sqlParams) cmd.Parameters.Add(new SqlParameter(p.ParameterName, p.SqlDbType) { Value = p.Value });

                await using var rd = await cmd.ExecuteReaderAsync();
                if (await rd.ReadAsync())
                {
                    vm.TotalIn = rd.GetDecimal(0);
                    vm.TotalOut = rd.GetDecimal(1);
                }
            }

            // ---- 4. Rows for the current page ----
            {
                var sql = @"
                SELECT
                    it.TransactionId,
                    p.ProductName,
                    c.CategoryName,
                    it.TransactionType,
                    it.QuantityIn,
                    it.QuantityOut,
                    it.TransactionDate,
                    it.Remarks,
                    u.FullName,
                    it.SaleId,
                    s.InvoiceNo
                FROM InventoryTransactions it
                INNER JOIN Products   p ON p.ProductId = it.ProductId
                INNER JOIN Categories c ON c.CategoryId = p.CategoryId
                INNER JOIN Users      u ON u.UserId    = it.UserId
                LEFT  JOIN Sales      s ON s.SaleId    = it.SaleId
                " + whereSql + @"
                ORDER BY it.TransactionDate DESC, it.TransactionId DESC
                OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;";

                await using var cmd = new SqlCommand(sql, conn);
                foreach (var p in sqlParams) cmd.Parameters.Add(new SqlParameter(p.ParameterName, p.SqlDbType) { Value = p.Value });
                cmd.Parameters.Add("@offset", System.Data.SqlDbType.Int).Value = (page - 1) * pageSize;
                cmd.Parameters.Add("@pageSize", System.Data.SqlDbType.Int).Value = pageSize;

                await using var rd = await cmd.ExecuteReaderAsync();
                while (await rd.ReadAsync())
                {
                    vm.Rows.Add(new StockReportRowDto
                    {
                        TransactionId = rd.GetInt32(0),
                        ProductName = rd.GetString(1),
                        CategoryName = rd.GetString(2),
                        TransactionType = rd.GetString(3),
                        QuantityIn = rd.GetDecimal(4),
                        QuantityOut = rd.GetDecimal(5),
                        TransactionDate = rd.GetDateTime(6),
                        Remarks = rd.IsDBNull(7) ? null : rd.GetString(7),
                        UserName = rd.GetString(8),
                        SaleId = rd.IsDBNull(9) ? null : rd.GetInt32(9),
                        InvoiceNo = rd.IsDBNull(10) ? null : rd.GetString(10)
                    });
                }
            }

            // ---- 5. Product dropdown ----
            {
                const string sql = @"
                SELECT p.ProductId, p.ProductName, p.Unit
                FROM Products p WHERE p.IsActive = 1 ORDER BY p.ProductName;";
                await using var cmd = new SqlCommand(sql, conn);
                await using var rd = await cmd.ExecuteReaderAsync();
                while (await rd.ReadAsync())
                {
                    vm.Products.Add(new StockRowDto
                    {
                        ProductId = rd.GetInt32(0),
                        ProductName = rd.GetString(1),
                        Unit = rd.IsDBNull(2) ? "Pcs" : rd.GetString(2)
                    });
                }
            }

            return View(vm);
        }

        // ─────────────────────────────────────────────────────────
        // GET: /StockReport/Pdf?type=Purchase&from=...&to=...
        // ─────────────────────────────────────────────────────────
        public async Task<IActionResult> Pdf(
            string? type = "All",
            DateTime? from = null,
            DateTime? to = null,
            int? productId = null)
        {
            var filter = new StockReportFilter
            {
                Type = string.IsNullOrEmpty(type) ? "All" : type,
                FromDate = from,
                ToDate = to,
                ProductId = productId
            };

            var rows = new List<StockReportRowDto>();
            string? productName = null;
            decimal totalIn = 0, totalOut = 0;

            await using var conn = new SqlConnection(_connStr);
            await conn.OpenAsync();

            var where = new List<string>();
            var sqlParams = new List<SqlParameter>();

            if (!string.IsNullOrEmpty(filter.Type) && filter.Type != "All")
            {
                where.Add("it.TransactionType = @type");
                sqlParams.Add(new SqlParameter("@type", System.Data.SqlDbType.VarChar, 30) { Value = filter.Type });
            }
            if (filter.FromDate.HasValue)
            {
                where.Add("it.TransactionDate >= @from");
                sqlParams.Add(new SqlParameter("@from", System.Data.SqlDbType.DateTime) { Value = filter.FromDate.Value });
            }
            if (filter.ToDate.HasValue)
            {
                where.Add("it.TransactionDate < @to");
                sqlParams.Add(new SqlParameter("@to", System.Data.SqlDbType.DateTime) { Value = filter.ToDate.Value.Date.AddDays(1) });
            }
            if (filter.ProductId.HasValue)
            {
                where.Add("it.ProductId = @pid");
                sqlParams.Add(new SqlParameter("@pid", System.Data.SqlDbType.Int) { Value = filter.ProductId.Value });

                await using var c1 = new SqlCommand("SELECT ProductName FROM Products WHERE ProductId = @pid", conn);
                c1.Parameters.Add("@pid", System.Data.SqlDbType.Int).Value = filter.ProductId.Value;
                productName = await c1.ExecuteScalarAsync() as string;
            }

            var whereSql = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";

            var sql = @"
            SELECT
                it.TransactionId,
                p.ProductName,
                c.CategoryName,
                it.TransactionType,
                it.QuantityIn,
                it.QuantityOut,
                it.TransactionDate,
                it.Remarks,
                u.FullName,
                s.InvoiceNo
            FROM InventoryTransactions it
            INNER JOIN Products   p ON p.ProductId = it.ProductId
            INNER JOIN Categories c ON c.CategoryId = p.CategoryId
            INNER JOIN Users      u ON u.UserId    = it.UserId
            LEFT  JOIN Sales      s ON s.SaleId    = it.SaleId
            " + whereSql + @"
            ORDER BY it.TransactionDate DESC, it.TransactionId DESC;";

            await using (var cmd = new SqlCommand(sql, conn))
            {
                foreach (var p in sqlParams)
                    cmd.Parameters.Add(new SqlParameter(p.ParameterName, p.SqlDbType) { Value = p.Value });

                await using var rd = await cmd.ExecuteReaderAsync();
                while (await rd.ReadAsync())
                {
                    var row = new StockReportRowDto
                    {
                        TransactionId = rd.GetInt32(0),
                        ProductName = rd.GetString(1),
                        CategoryName = rd.GetString(2),
                        TransactionType = rd.GetString(3),
                        QuantityIn = rd.GetDecimal(4),
                        QuantityOut = rd.GetDecimal(5),
                        TransactionDate = rd.GetDateTime(6),
                        Remarks = rd.IsDBNull(7) ? null : rd.GetString(7),
                        UserName = rd.GetString(8),
                        InvoiceNo = rd.IsDBNull(9) ? null : rd.GetString(9)
                    };
                    totalIn += row.QuantityIn;
                    totalOut += row.QuantityOut;
                    rows.Add(row);
                }
            }

            // ---- Build PDF ----
            var pdf = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4.Landscape());
                    page.Margin(20);
                    page.DefaultTextStyle(t => t.FontSize(10));

                    // Header
                    page.Header().Column(col =>
                    {
                        col.Item().Row(r =>
                        {
                            r.RelativeItem().Text("Bakery POS").FontSize(18).Bold().FontColor(Colors.Brown.Medium);
                            r.RelativeItem().AlignRight().Column(c =>
                            {
                                c.Item().Text("Stock Report").FontSize(14).Bold();
                                c.Item().Text($"Generated: {DateTime.Now:dd MMM yyyy HH:mm}").FontSize(9).FontColor(Colors.Grey.Darken1);
                            });
                        });

                        // Filter line
                        col.Item().PaddingTop(6).Text(txt =>
                        {
                            txt.Span("Type: ").Bold();
                            txt.Span(filter.Type ?? "All");

                            txt.Span("    From: ").Bold();
                            txt.Span(filter.FromDate.HasValue ? filter.FromDate.Value.ToString("dd MMM yyyy") : "—");

                            txt.Span("    To: ").Bold();
                            txt.Span(filter.ToDate.HasValue ? filter.ToDate.Value.ToString("dd MMM yyyy") : "—");

                            if (!string.IsNullOrEmpty(productName))
                            {
                                txt.Span("    Product: ").Bold();
                                txt.Span(productName);
                            }
                        });

                        col.Item().PaddingTop(4).Row(r =>
                        {
                            r.RelativeItem().Text($"Total In:  +{totalIn:N3}").FontColor(Colors.Green.Darken2);
                            r.RelativeItem().Text($"Total Out: -{totalOut:N3}").FontColor(Colors.Red.Darken2);
                            r.RelativeItem().Text($"Net: {totalIn - totalOut:N3}").Bold();
                            r.RelativeItem().AlignRight().Text($"Rows: {rows.Count}").FontColor(Colors.Grey.Darken1);
                        });

                        col.Item().PaddingVertical(4).LineHorizontal(1).LineColor(Colors.Grey.Lighten2);
                    });

                    // Content
                    page.Content().PaddingTop(6).Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.ConstantColumn(28);   // #
                            cols.ConstantColumn(64);   // Date
                            cols.RelativeColumn(2.5f); // Product
                            cols.ConstantColumn(70);   // Type
                            cols.ConstantColumn(55);   // In
                            cols.ConstantColumn(55);   // Out
                            cols.RelativeColumn(2);    // Remarks
                            cols.ConstantColumn(60);   // User
                            cols.ConstantColumn(80);   // Ref
                        });

                        // Header row
                        table.Header(h =>
                        {
                            h.Cell().Background(Colors.Brown.Lighten3).Padding(3).Text("#").Bold();
                            h.Cell().Background(Colors.Brown.Lighten3).Padding(3).Text("Date").Bold();
                            h.Cell().Background(Colors.Brown.Lighten3).Padding(3).Text("Product").Bold();
                            h.Cell().Background(Colors.Brown.Lighten3).Padding(3).Text("Type").Bold();
                            h.Cell().Background(Colors.Brown.Lighten3).Padding(3).AlignRight().Text("In").Bold();
                            h.Cell().Background(Colors.Brown.Lighten3).Padding(3).AlignRight().Text("Out").Bold();
                            h.Cell().Background(Colors.Brown.Lighten3).Padding(3).Text("Remarks").Bold();
                            h.Cell().Background(Colors.Brown.Lighten3).Padding(3).Text("User").Bold();
                            h.Cell().Background(Colors.Brown.Lighten3).Padding(3).Text("Ref").Bold();
                        });

                        // Data rows
                        var i = 0;
                        foreach (var row in rows)
                        {
                            i++;
                            var bg = i % 2 == 0 ? Colors.Grey.Lighten4 : Colors.White;

                            table.Cell().Background(bg).Padding(3).Text(i.ToString());
                            table.Cell().Background(bg).Padding(3).Text(row.TransactionDate.ToString("dd/MM/yy HH:mm"));
                            table.Cell().Background(bg).Padding(3).Text(row.ProductName);
                            table.Cell().Background(bg).Padding(3).Text(row.TransactionType);
                            table.Cell().Background(bg).Padding(3).AlignRight().Text(row.QuantityIn > 0 ? row.QuantityIn.ToString("N3") : "");
                            table.Cell().Background(bg).Padding(3).AlignRight().Text(row.QuantityOut > 0 ? row.QuantityOut.ToString("N3") : "");
                            table.Cell().Background(bg).Padding(3).Text(row.Remarks ?? "");
                            table.Cell().Background(bg).Padding(3).Text(row.UserName);
                            table.Cell().Background(bg).Padding(3).Text(row.InvoiceNo ?? "");
                        }
                    });

                    // Footer
                    page.Footer().AlignCenter().Text(txt =>
                    {
                        txt.Span("Page ");
                        txt.CurrentPageNumber();
                        txt.Span(" of ");
                        txt.TotalPages();
                    });
                });
            });

            var fileName = $"StockReport_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
            return File(pdf.GeneratePdf(), "application/pdf", fileName);
        }
    }
}
