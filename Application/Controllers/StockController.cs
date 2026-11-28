using Application.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Security.Claims;

namespace Application.Controllers;

[Authorize]
public class StockController : Controller
{
    private readonly string _connStr;

    public StockController(IConfiguration config)
    {
        _connStr = config.GetConnectionString("DefaultConnection")!;
    }

    // ─────────────────────────────────────────────────────────
    // GET: /Stock  →  current stock grid + add form
    // ─────────────────────────────────────────────────────────
    public async Task<IActionResult> Index()
    {
        var vm = new StockIndexViewModel();

        await using var conn = new SqlConnection(_connStr);
        await conn.OpenAsync();

        // ---- 1. Current stock per product ----
        {
            const string sql = @"
                SELECT
                    p.ProductId,
                    p.ProductName,
                    c.CategoryName,
                    p.Unit,
                    p.PurchasePrice,
                    ISNULL(SUM(it.QuantityIn),  0) AS TotalIn,
                    ISNULL(SUM(it.QuantityOut), 0) AS TotalOut
                FROM Products p
                INNER JOIN Categories c ON c.CategoryId = p.CategoryId
                LEFT JOIN InventoryTransactions it ON it.ProductId = p.ProductId
                WHERE p.IsActive = 1
                GROUP BY p.ProductId, p.ProductName, c.CategoryName, p.Unit, p.PurchasePrice
                ORDER BY p.ProductName;";

            await using var cmd = new SqlCommand(sql, conn);
            await using var rd = await cmd.ExecuteReaderAsync();
            while (await rd.ReadAsync())
            {
                vm.Rows.Add(new StockRowDto
                {
                    ProductId = rd.GetInt32(0),
                    ProductName = rd.GetString(1),
                    CategoryName = rd.GetString(2),
                    Unit = rd.IsDBNull(3) ? "Pcs" : rd.GetString(3),
                    PurchasePrice = rd.GetDecimal(4),
                    TotalIn = rd.GetDecimal(5),
                    TotalOut = rd.GetDecimal(6)
                });
            }
        }

        vm.TotalStockValue = vm.Rows.Sum(r => r.StockValue);

        // ---- 2. Categories (for filter dropdown) ----
        {
            const string sql = "SELECT CategoryId, CategoryName FROM Categories WHERE IsActive = 1 ORDER BY CategoryName;";
            await using var cmd = new SqlCommand(sql, conn);
            await using var rd = await cmd.ExecuteReaderAsync();
            while (await rd.ReadAsync())
            {
                vm.Categories.Add(new Category
                {
                    CategoryId = rd.GetInt32(0),
                    CategoryName = rd.GetString(1)
                });
            }
        }

        // ---- 3. Products (for the add form) ----
        {
            const string sql = @"
                SELECT ProductId, ProductName, PurchasePrice, Unit
                FROM Products WHERE IsActive = 1 ORDER BY ProductName;";
            await using var cmd = new SqlCommand(sql, conn);
            await using var rd = await cmd.ExecuteReaderAsync();
            while (await rd.ReadAsync())
            {
                vm.Products.Add(new Product
                {
                    ProductId = rd.GetInt32(0),
                    ProductName = rd.GetString(1),
                    PurchasePrice = rd.GetDecimal(2),
                    Unit = rd.IsDBNull(3) ? "Pcs" : rd.GetString(3)
                });
            }
        }

        return View(vm);
    }

    // ─────────────────────────────────────────────────────────
    // POST: /Stock/Add  →  insert a stock-in transaction
    // ─────────────────────────────────────────────────────────
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(AddStockRequest req)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Please fix the form errors.";
            return RedirectToAction(nameof(Index));
        }

        // Validate transaction type — must match the CHECK constraint
        var allowedTypes = new[] { "Purchase", "Opening", "Adjustment" };
        if (!allowedTypes.Contains(req.TransactionType))
        {
            TempData["Error"] = "Invalid transaction type.";
            return RedirectToAction(nameof(Index));
        }

        if (req.Quantity <= 0)
        {
            TempData["Error"] = "Quantity must be greater than zero.";
            return RedirectToAction(nameof(Index));
        }

        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userIdClaim))
            return Unauthorized();

        var userId = int.Parse(userIdClaim);

        var remarks = (req.Remarks ?? "").Trim();
        if (remarks.Length > 200) remarks = remarks.Substring(0, 200);
        if (remarks.Length == 0) remarks = null!;

        await using var conn = new SqlConnection(_connStr);
        await conn.OpenAsync();

        // Verify product exists & is active
        {
            await using var cmd = new SqlCommand(
                "SELECT COUNT(1) FROM Products WHERE ProductId = @pid AND IsActive = 1", conn);
            cmd.Parameters.Add("@pid", System.Data.SqlDbType.Int).Value = req.ProductId;
            var exists = (int)(await cmd.ExecuteScalarAsync() ?? 0);
            if (exists == 0)
            {
                TempData["Error"] = "Product not found or inactive.";
                return RedirectToAction(nameof(Index));
            }
        }

        // Insert into InventoryTransactions
        {
            const string sql = @"
                INSERT INTO InventoryTransactions
                    (ProductId, TransactionType, SaleId, QuantityIn, QuantityOut,
                     TransactionDate, Remarks, UserId, CreatedDate)
                VALUES
                    (@pid, @type, NULL, @qtyIn, 0,
                     GETDATE(), @remarks, @uid, GETDATE());";

            await using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.Add("@pid", System.Data.SqlDbType.Int).Value = req.ProductId;
            cmd.Parameters.Add("@type", System.Data.SqlDbType.VarChar, 30).Value = req.TransactionType;
            cmd.Parameters.Add("@qtyIn", System.Data.SqlDbType.Decimal).Value = req.Quantity;
            cmd.Parameters.Add("@remarks", System.Data.SqlDbType.VarChar, 200).Value =
                (object?)remarks ?? DBNull.Value;
            cmd.Parameters.Add("@uid", System.Data.SqlDbType.Int).Value = userId;

            await cmd.ExecuteNonQueryAsync();
        }

        TempData["Success"] = $"Added {req.Quantity:N3} unit(s) to stock ({req.TransactionType}).";
        return RedirectToAction(nameof(Index));
    }

    // ─────────────────────────────────────────────────────────
    // GET: /Stock/History?productId=5  →  transactions list
    // ─────────────────────────────────────────────────────────
    public async Task<IActionResult> History(int? productId = null, int page = 1, int pageSize = 50)
    {
        if (page < 1) page = 1;
        if (pageSize < 10) pageSize = 10;
        if (pageSize > 200) pageSize = 200;

        var rows = new List<StockHistoryDto>();
        var totalCount = 0;

        await using var conn = new SqlConnection(_connStr);
        await conn.OpenAsync();

        // Count first (paging)
        {
            var sql = "SELECT COUNT(1) FROM InventoryTransactions WHERE 1 = 1";
            if (productId.HasValue) sql += " AND ProductId = @pid";

            await using var cmd = new SqlCommand(sql, conn);
            if (productId.HasValue)
                cmd.Parameters.Add("@pid", System.Data.SqlDbType.Int).Value = productId.Value;

            totalCount = (int)(await cmd.ExecuteScalarAsync() ?? 0);
        }

        // Fetch page
        {
            var sql = @"
                SELECT
                    it.TransactionId,
                    p.ProductName,
                    it.TransactionType,
                    it.QuantityIn,
                    it.QuantityOut,
                    it.TransactionDate,
                    it.Remarks,
                    u.FullName,
                    it.SaleId,
                    s.InvoiceNo
                FROM InventoryTransactions it
                INNER JOIN Products p ON p.ProductId = it.ProductId
                INNER JOIN Users u    ON u.UserId    = it.UserId
                LEFT  JOIN Sales s    ON s.SaleId    = it.SaleId
                WHERE 1 = 1";

            if (productId.HasValue) sql += " AND it.ProductId = @pid";

            sql += @"
                ORDER BY it.TransactionDate DESC, it.TransactionId DESC
                OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;";

            await using var cmd = new SqlCommand(sql, conn);
            if (productId.HasValue)
                cmd.Parameters.Add("@pid", System.Data.SqlDbType.Int).Value = productId.Value;
            cmd.Parameters.Add("@offset", System.Data.SqlDbType.Int).Value = (page - 1) * pageSize;
            cmd.Parameters.Add("@pageSize", System.Data.SqlDbType.Int).Value = pageSize;

            await using var rd = await cmd.ExecuteReaderAsync();
            while (await rd.ReadAsync())
            {
                rows.Add(new StockHistoryDto
                {
                    TransactionId = rd.GetInt32(0),
                    ProductName = rd.GetString(1),
                    TransactionType = rd.GetString(2),
                    QuantityIn = rd.GetDecimal(3),
                    QuantityOut = rd.GetDecimal(4),
                    TransactionDate = rd.GetDateTime(5),
                    Remarks = rd.IsDBNull(6) ? null : rd.GetString(6),
                    UserName = rd.GetString(7),
                    SaleId = rd.IsDBNull(8) ? null : rd.GetInt32(8),
                    InvoiceNo = rd.IsDBNull(9) ? null : rd.GetString(9)
                });
            }
        }

        ViewBag.ProductId = productId;
        ViewBag.Page = page;
        ViewBag.PageSize = pageSize;
        ViewBag.TotalCount = totalCount;
        ViewBag.TotalPages = (int)Math.Ceiling(totalCount / (double)pageSize);

        return View(rows);
    }
}