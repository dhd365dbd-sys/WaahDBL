using WaahDBL.Metadata;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// 连接用例的实体组。
    /// <para>
    /// 文档用的三张表是 <c>Order</c> / <c>Custom</c> / <c>OrderDetail</c>；本文件逐一对应成
    /// <see cref="ShopOrder"/>（订单，主表）/ <see cref="Customer"/>（客户，左联对象）/
    /// <see cref="OrderItem"/>（明细，一对多右表）。<b>为什么叫 <c>ShopOrder</c> 而不是 <c>Order</c></b>：
    /// 测试文件普遍 <c>using System.Linq;</c>，而 <c>Order</c> 这个名字在多处 lambda 里读起来
    /// 与 <c>OrderBy</c> 混淆；换个名字只为可读性，映射的表仍是 <c>smoke_order</c>。
    /// </para>
    /// <para>
    /// <b>表名一律 <c>smoke_</c> 前缀</b>：<see cref="RealDbTargets.AssertFingerprint"/> 用
    /// <c>NOT LIKE 'smoke%'</c>（Oracle / SQLite 用 <c>%_smoke_%</c>）把测试自建表排除在
    /// 「71 张业务表」之外，漏了这个前缀会让并行时的指纹校验偶发多数一张表。
    /// </para>
    /// </summary>
    [Table("smoke_customer", Schema = RealDbTargets.TestSchema)]
    public class Customer
    {
        /// <summary>自增主键。每轮 <see cref="RealDbJoinScratch.Recreate"/> 重建表，id 稳定从 1 起。</summary>
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        /// <summary>客户名。种子固定 Alice / Bob / Carol / Dave。</summary>
        [Column(Name = "name")]
        public string Name { get; set; }

        /// <summary>城市，<b>可空</b>：Dave 故意留 NULL，用来验「外连接右侧为 NULL」与 <c>IS NULL</c> 条件。</summary>
        [Column(Name = "city")]
        public string City { get; set; }
    }

    /// <summary>订单（联表的主表）。<c>customerid</c> 故意允许「悬空值」，见 <see cref="RealDbJoinScratch.Seed"/>。</summary>
    [Table("smoke_order", Schema = RealDbTargets.TestSchema)]
    public class ShopOrder
    {
        /// <summary>自增主键。</summary>
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        /// <summary>
        /// 客户外键。<b>特意不做数据库外键约束</b>：种子第 6 行填 99（不存在的客户），
        /// 用来制造「INNER JOIN 丢掉一行、LEFT JOIN 保留一行」的对照面 —— 这是联表用例最容易回到的错误形态。
        /// </summary>
        [Column(Name = "customerid")]
        public int CustomerId { get; set; }

        /// <summary>订单号，形如 <c>ORD-001</c>，用于断言「取到的是哪一行」。</summary>
        [Column(Name = "orderno")]
        public string OrderNo { get; set; }

        /// <summary>金额：分组求和与 <c>HAVING</c> 的载体。</summary>
        [Column(Name = "amount")]
        public decimal Amount { get; set; }

        /// <summary>状态 <c>PAID</c> / <c>NEW</c>：投影去重与条件过滤的载体。</summary>
        [Column(Name = "status")]
        public string Status { get; set; }
    }

    /// <summary>订单明细（一对多的「多」端）。订单 5、6 故意没有明细。</summary>
    [Table("smoke_orderitem", Schema = RealDbTargets.TestSchema)]
    public class OrderItem
    {
        /// <summary>自增主键。</summary>
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        /// <summary>所属订单 id。</summary>
        [Column(Name = "orderid")]
        public int OrderId { get; set; }

        /// <summary>商品名。</summary>
        [Column(Name = "productname")]
        public string ProductName { get; set; }

        /// <summary>单价。</summary>
        [Column(Name = "price")]
        public decimal Price { get; set; }

        /// <summary>数量：<c>价格 × 数量</c> 用来验「跨表表达式投影」。</summary>
        [Column(Name = "qty")]
        public int Qty { get; set; }
    }

    /// <summary>
    /// 具名投影目标（对照文档 §一 语法糖1 的 <c>new ViewOrder { … }</c>）。
    /// <para>
    /// 文档示例投影到 <c>ViewOrder</c> 这个<b>新建类</b>；本文件用同一手法验「投影到具名类型」，
    /// 与匿名对象、以及常量混排三种形态并列 —— 这三条正是 <c>Select</c> 的手动映射全貌。
    /// </para>
    /// </summary>
    public class OrderCustomerView
    {
        /// <summary>订单 id（来自主表 <c>smoke_order.id</c>）。</summary>
        public int OrderId { get; set; }

        /// <summary>订单号（来自主表）。</summary>
        public string OrderNo { get; set; }

        /// <summary>客户名（来自从表 <c>smoke_customer.name</c>，文档里的 <c>CustomName</c>）。</summary>
        public string CustomerName { get; set; }
    }

    /// <summary>
    /// <c>WithSubQuery</c> 派生表的结果类型（<b>无 <c>[Table]</c></b> ⇒ 投影类占位，靠子查询填充）。
    /// <para>
    /// 与 <see cref="OrderCustomerView"/> 的区别：后者是 <c>Select</c> 的<b>投影结果类型</b>（不占 FROM 表位），
    /// 本类型是<b>FROM 表位上的占位</b>（形如 <c>db.From&lt;ShopOrder, OrderLineTotal&gt;("o", "t")</c>），
    /// 必须由 <c>WithSubQuery("t", …)</c> 绑定成派生表，否则构建期抛（V49 守卫）。
    /// </para>
    /// </summary>
    public class OrderLineTotal
    {
        /// <summary>订单 id（内层按 <c>smoke_orderitem.orderid</c> 分组，外层用它关联主表）。</summary>
        public int OrderId { get; set; }

        /// <summary>明细金额合计（<c>SUM(price * qty)</c>）。</summary>
        public decimal Total { get; set; }
    }
}
