using Microsoft.AspNetCore.Mvc.Rendering;
using System.ComponentModel.DataAnnotations;

namespace Application.Models
{
    public class ProductListViewModel
    {
        public List<Product> Products { get; set; } = new();
        public Dictionary<int, string> CategoryNames { get; set; } = new();
    }
    public class ProductFormViewModel
    {
        public Product Product { get; set; } = new();
        public List<SelectListItem> Categories { get; set; } = new();
    }
    public class StockRowDto
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; } = "";
        public string CategoryName { get; set; } = "";
        public string Unit { get; set; } = "Pcs";
        public decimal TotalIn { get; set; }
        public decimal TotalOut { get; set; }
        public decimal Balance => TotalIn - TotalOut;
        public decimal PurchasePrice { get; set; }
        public decimal StockValue => Balance * PurchasePrice;
    }

    // For the "Add Stock" form post
    public class AddStockRequest
    {
        [Required(ErrorMessage = "Select a product")]
        public int ProductId { get; set; }

        [Required(ErrorMessage = "Quantity is required")]
        [Range(0.001, 1000000, ErrorMessage = "Quantity must be greater than 0")]
        public decimal Quantity { get; set; }

        [Required]
        public string TransactionType { get; set; } = "Purchase";   // Purchase | Opening | Adjustment

        [StringLength(200)]
        public string? Remarks { get; set; }
    }

    // For the history page
    public class StockHistoryDto
    {
        public int TransactionId { get; set; }
        public string ProductName { get; set; } = "";
        public string TransactionType { get; set; } = "";
        public decimal QuantityIn { get; set; }
        public decimal QuantityOut { get; set; }
        public DateTime TransactionDate { get; set; }
        public string? Remarks { get; set; }
        public string UserName { get; set; } = "";
        public int? SaleId { get; set; }
        public string? InvoiceNo { get; set; }
    }

    // Wrapper for the Index page
    public class StockIndexViewModel
    {
        public List<StockRowDto> Rows { get; set; } = new();
        public AddStockRequest NewStock { get; set; } = new();
        public List<Category> Categories { get; set; } = new();
        public List<Product> Products { get; set; } = new();
        public decimal TotalStockValue { get; set; }
    }
}
