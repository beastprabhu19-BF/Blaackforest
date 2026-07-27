using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    [Table("transorder")]
    public class TransOrder
    {
        [Key]
        [Column("transid")]
        public int TransId { get; set; }

        

        [Column("CompanyId")]
        public Guid? CompanyId { get; set; }

        [Column("TenantId")]
        public Guid? TenantId { get; set; }

        [Column("orderid")]
        public int? OrderId { get; set; }

        [Column("billno")]
        [StringLength(50)]
        public string? BillNo { get; set; }

        [Column("categoryid")]
        [StringLength(50)]
        public string? CategoryId { get; set; }

        [Column("subcategoryid")]
        [StringLength(50)]
        public string? SubCategoryId { get; set; }

        [Column("qty", TypeName = "numeric(10, 2)")]
        public decimal? Qty { get; set; }

        [Column("rate", TypeName = "numeric(10, 2)")]
        public decimal? Rate { get; set; }

        [Column("amount", TypeName = "numeric(12, 2)")]
        public decimal? Amount { get; set; }

        [Column("stockid")]
        public int? StockId { get; set; }

        [Column("istransfer")]
        public bool? IsTransfer { get; set; }

        [Column("gst")]
        public decimal? Gst { get; set; }

        [Column("isnormal")]
        [StringLength(50)]
        public string? IsNormal { get; set; }

        [Column("disc")]
        public decimal? Disc { get; set; }

        [Column("modelno")]
        [StringLength(100)]
        public string? ModelNo { get; set; }

        [Column("modelimgpath")]
        [StringLength(255)]
        public string? ModelImgPath { get; set; }

        [Column("onlinesync")]
        [StringLength(50)]
        public string? OnlineSync { get; set; }

        [Column("onlinecomment")]
        [StringLength(255)]
        public string? OnlineComment { get; set; }

        [Column("onlinesyncdate")]
        public DateTime? OnlineSyncDate { get; set; }

        [Column("packingtype")]
        [StringLength(50)]
        public string? PackingType { get; set; }

        [Column("noofpack")]
        public double? NoOfPack { get; set; }

        [Column("packingnotes")]
        [StringLength(255)]
        public string? PackingNotes { get; set; }

        [Column("subcatid")]
        public int? SubCatId { get; set; }

        [Column("flavour")]
        public int? Flavour { get; set; }

        [Column("messageoncake")]
        [StringLength(255)]
        public string? MessageOnCake { get; set; }

        [Column("splinstruction")]
        [StringLength(255)]
        public string? SplInstruction { get; set; }

        [Column("uploadphoto")]
        [StringLength(255)]
        public string? UploadPhoto { get; set; }

        [Column("reference1")]
        [StringLength(100)]
        public string? Reference1 { get; set; }

        [Column("reference2")]
        [StringLength(100)]
        public string? Reference2 { get; set; }

        [Column("cattype")]
        [StringLength(50)]
        public string? CatType { get; set; }

        [Column("itemtype")]
        [StringLength(50)]
        public string? ItemType { get; set; }

        [Column("voicemsg")]
        [StringLength(255)]
        public string? VoiceMsg { get; set; }

        [Column("shapeid")]
        public int? ShapeId { get; set; }

        [Column("shaperate")]
        public decimal? ShapeRate { get; set; }

        [Column("subshaperate")]
        public decimal? SubShapeRate { get; set; }

        [Column("noveltyrate")]
        public decimal? NoveltyRate { get; set; }

        [Column("subnoveltyrate")]
        public decimal? SubNoveltyRate { get; set; }

        [Column("unitmrp")]
        public decimal? UnitMrp { get; set; }

        [Column("mrpamount")]
        public decimal? MrpAmount { get; set; }

        [Column("itemsubamount")]
        public decimal? ItemSubAmount { get; set; }

        [Column("noveltyid")]
        [StringLength(50)]
        public string? NoveltyId { get; set; }

        [Column("setid")]
        public int? SetId { get; set; }

        [Column("setnarration")]
        [StringLength(255)]
        public string? SetNarration { get; set; }

        [Column("unitid")]
        public int? UnitId { get; set; }

        [Column("fullitemid")]
        [StringLength(100)]
        public string? FullItemId { get; set; }

        [Column("prodcode")]
        [StringLength(100)]
        public string? ProdCode { get; set; }

        [Column("minhour")]
        [StringLength(50)]
        public string? MinHour { get; set; }

        [Column("productiontype")]
        [StringLength(50)]
        public string? ProductionType { get; set; }

        
    }
}
