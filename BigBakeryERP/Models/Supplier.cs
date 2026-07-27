using System;

namespace BigBakeryERP.Models
{
    public class Supplier
    {
        public int ContactId { get; set; }
        public int? UserID { get; set; }
        public string CustomerName { get; set; }
        public string PrimaryMobile { get; set; }
        public int PaymentDays { get; set; }
        public string PhoneNo { get; set; }
        public string Area { get; set; }
        public string Address { get; set; }
        public string City { get; set; }
        public string Pincode { get; set; }
        public string Email { get; set; }
        public int IsDelete { get; set; } = 0;
        public int? ContactTypeID { get; set; }
        public int? CustomerID { get; set; }
        public string IsActive { get; set; }
        public int? LedgerId { get; set; }
        public string Disc { get; set; }
        public string GstNo { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }
        public int? BranchId { get; set; }
        public string Province { get; set; }
        public string CompanyName { get; set; }
        public string AlternativeNo { get; set; }
        public string SecondaryContactName { get; set; }
        public int ContactTypeId { get; set; }
        public string SecondaryMobile { get; set; }
        public string BankName { get; set; }
        public string BranchName { get; set; }
        public string IfscCode { get; set; }
        public string AccountNo { get; set; }
        public string Designation { get; set; }
        public int? State { get; set; }
        public Guid CompanyId { get; set; }
    }
}
