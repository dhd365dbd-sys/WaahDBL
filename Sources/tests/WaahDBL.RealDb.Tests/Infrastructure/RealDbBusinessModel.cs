using System;
using WaahDBL.Metadata;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    // 三库的表名 / 列名全部用小写。这不是风格问题，是「一份模型跑三个引擎」的硬前提：
    //   · SQL Server 默认排序规则不区分大小写，大小写怎么写都能命中；
    //   · MySQL 本机 lower_case_table_names=1，表名落盘即小写；
    //   · PostgreSQL 的带引号标识符<b>区分</b>大小写，写错一个字母就是「表不存在」。
    // 只有全小写能在三家上同时成立。
    //
    // ★ 全部映射到测试自建的 smoke_* 表，不读任何第三方示例库的数据：
    //   数据由 RealDbBusinessScratch.Seed 灌入（固定、可推导），
    //   用例的期望值因此可以手工算出来，而不是「抄一遍真实库的返回」。

    /// <summary><c>waahdbltest.smoke_person</c>（12 行，测试自建）—— 单表用例与布尔谓词的主对象。</summary>
    [Table("smoke_person", Schema = RealDbTargets.TestSchema)]
    public class Person
    {
        [Column(Name = "businessentityid", IsPrimary = true)]
        public int BusinessEntityId { get; set; }

        [Column(Name = "persontype")]
        public string PersonType { get; set; }

        /// <summary><c>bit</c> / <c>boolean</c> 列，用来验布尔值在值位与谓词位的写法差异。</summary>
        [Column(Name = "namestyle")]
        public bool NameStyle { get; set; }

        [Column(Name = "title")]
        public string Title { get; set; }

        [Column(Name = "firstname")]
        public string FirstName { get; set; }

        [Column(Name = "middlename")]
        public string MiddleName { get; set; }

        [Column(Name = "lastname")]
        public string LastName { get; set; }

        [Column(Name = "suffix")]
        public string Suffix { get; set; }

        [Column(Name = "emailpromotion")]
        public int EmailPromotion { get; set; }

        [Column(Name = "modifieddate")]
        public DateTime ModifiedDate { get; set; }
    }

    /// <summary><c>waahdbltest.smoke_order_header</c>（12 行，测试自建）—— <c>onlineorderflag</c> 是 8 真 / 4 假的布尔列。</summary>
    [Table("smoke_order_header", Schema = RealDbTargets.TestSchema)]
    public class SalesOrderHeader
    {
        [Column(Name = "salesorderid", IsPrimary = true)]
        public int SalesOrderId { get; set; }

        [Column(Name = "orderdate")]
        public DateTime OrderDate { get; set; }

        [Column(Name = "duedate")]
        public DateTime DueDate { get; set; }

        [Column(Name = "shipdate")]
        public DateTime? ShipDate { get; set; }

        /// <summary>布尔列（<c>bit</c> / <c>boolean</c> / <c>tinyint(1)</c>）。</summary>
        [Column(Name = "onlineorderflag")]
        public bool OnlineOrderFlag { get; set; }

        [Column(Name = "salesordernumber")]
        public string SalesOrderNumber { get; set; }

        [Column(Name = "customerid")]
        public int CustomerId { get; set; }

        [Column(Name = "subtotal")]
        public decimal SubTotal { get; set; }

        [Column(Name = "taxamt")]
        public decimal TaxAmt { get; set; }

        [Column(Name = "freight")]
        public decimal Freight { get; set; }

        [Column(Name = "totaldue")]
        public decimal TotalDue { get; set; }
    }

    /// <summary><c>waahdbltest.smoke_order_detail</c>（24 行，测试自建）—— 复合主键，JOIN 用例的右表。</summary>
    [Table("smoke_order_detail", Schema = RealDbTargets.TestSchema)]
    public class SalesOrderDetail
    {
        [Column(Name = "salesorderid", IsPrimary = true)]
        public int SalesOrderId { get; set; }

        /// <summary>
        /// 复合主键的第二列。<b>自建表里不是自增列</b>（种子显式给值），
        /// 所以这里没有 <c>IsIdentity</c> —— 带上的话实体的批量插入会跳过它，
        /// 撞 NOT NULL 约束（实测五家全报错）。
        /// </summary>
        [Column(Name = "salesorderdetailid", IsPrimary = true)]
        public int SalesOrderDetailId { get; set; }

        [Column(Name = "orderqty")]
        public short OrderQty { get; set; }

        [Column(Name = "productid")]
        public int ProductId { get; set; }

        [Column(Name = "unitprice")]
        public decimal UnitPrice { get; set; }

        [Column(Name = "unitpricediscount")]
        public decimal UnitPriceDiscount { get; set; }

        /// <summary>
        /// 自建表里是<b>普通列</b>（值 = <c>orderqty × unitprice × (1 − discount)</c>，由种子数据算好写入）。
        /// <para>
        /// 原第三方示例库里它是计算列，因此那张表<b>不能参与 DML</b>；自建表没有这个限制，
        /// 但仍只被 SELECT 读 —— DML 用例统一落在 <c>smoke_scratch</c> 这类单表上。
        /// </para>
        /// </summary>
        [Column(Name = "linetotal")]
        public decimal LineTotal { get; set; }
    }

    /// <summary><c>waahdbltest.smoke_product</c>（12 行，测试自建）—— 聚合、CASE、NULL 排序的样本。</summary>
    [Table("smoke_product", Schema = RealDbTargets.TestSchema)]
    public class Product
    {
        [Column(Name = "productid", IsPrimary = true)]
        public int ProductId { get; set; }

        [Column(Name = "name")]
        public string Name { get; set; }

        [Column(Name = "productnumber")]
        public string ProductNumber { get; set; }

        [Column(Name = "makeflag")]
        public bool MakeFlag { get; set; }

        [Column(Name = "finishedgoodsflag")]
        public bool FinishedGoodsFlag { get; set; }

        /// <summary>可空字符串列，NULL 排序方向差异就是靠它测出来的。</summary>
        [Column(Name = "color")]
        public string Color { get; set; }

        [Column(Name = "safetystocklevel")]
        public short SafetyStockLevel { get; set; }

        [Column(Name = "reorderpoint")]
        public short ReorderPoint { get; set; }

        [Column(Name = "standardcost")]
        public decimal StandardCost { get; set; }

        [Column(Name = "listprice")]
        public decimal ListPrice { get; set; }

        [Column(Name = "sellstartdate")]
        public DateTime SellStartDate { get; set; }

        [Column(Name = "sellenddate")]
        public DateTime? SellEndDate { get; set; }

        [Column(Name = "modifieddate")]
        public DateTime ModifiedDate { get; set; }
    }

    /// <summary>
    /// DML 专用小表：测试前重建、测试后删除，<b>绝不碰 AdventureWorks 的业务表</b>。
    /// <para>
    /// 为什么必须自己有张表：业务表的列太多（486 列里随便挑一张都有计算列、外键、CHECK），
    /// 拿来做 INSERT / UPDATE 会被约束挡住，测出来的是「约束」而不是「ORM 生成的 DML」。
    /// </para>
    /// </summary>
    [Table("smoke_scratch", Schema = RealDbTargets.TestSchema)]
    public class Scratch
    {
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "name")]
        public string Name { get; set; }

        [Column(Name = "qty")]
        public decimal Qty { get; set; }

        [Column(Name = "flag")]
        public bool Flag { get; set; }

        [Column(Name = "created")]
        public DateTime Created { get; set; }
    }
}
