namespace Application.Models
{

    public class StockReportFilter
    {
        public string? Type { get; set; }          // All | Purchase | Opening | Adjustment | Sale
        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }
        public int? ProductId { get; set; }
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 50;
    }

    public class StockReportRowDto
    {
        public int TransactionId { get; set; }
        public string ProductName { get; set; } = "";
        public string CategoryName { get; set; } = "";
        public string TransactionType { get; set; } = "";
        public decimal QuantityIn { get; set; }
        public decimal QuantityOut { get; set; }
        public DateTime TransactionDate { get; set; }
        public string? Remarks { get; set; }
        public string UserName { get; set; } = "";
        public int? SaleId { get; set; }
        public string? InvoiceNo { get; set; }
    }

    public class StockReportViewModel
    {
        public StockReportFilter Filter { get; set; } = new();
        public List<StockReportRowDto> Rows { get; set; } = new();
        public List<StockRowDto> Products { get; set; } = new();

        public int TotalCount { get; set; }
        public int TotalPages { get; set; }

        // Summary figures (for PDF header)
        public decimal TotalIn { get; set; }
        public decimal TotalOut { get; set; }
        public decimal Balance => TotalIn - TotalOut;
    }
}