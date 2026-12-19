using System;

namespace WaahDBL.Metadata
{
    /// <summary>
    /// 表映射特性。
    /// <para>
    /// 设计来源（V15 §2.1）：表名/列名**恒等，不做任何约定转换**——
    /// 真实库是 <c>tb_PP_Lotdetail</c> 这种命名，任何约定都猜不中，
    /// 所以特性是一等公民、约定不参与猜测。
    /// </para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class TableAttribute : Attribute
    {
        /// <summary>表名覆盖。缺省 = 类名原样（不复数化）。</summary>
        public string Name { get; set; }

        /// <summary>架构/模式前缀（<c>dbo</c> / <c>public</c>）。null = 不生成前缀。</summary>
        public string Schema { get; set; }

        /// <summary>只读标记（视图映射）。置 true 后一切 DML 在构建期抛（V15 §4.3）。</summary>
        public bool ReadOnly { get; set; }

        /// <summary>
        /// 构造特性。
        /// </summary>
        public TableAttribute()
        {
        }

        /// <summary>
        /// 构造特性并指定表名。
        /// </summary>
        /// <param name="name">表名。</param>
        public TableAttribute(string name)
        {
            Name = name;
        }
    }

    /// <summary>
    /// 列映射特性——**单特性一揽子**（V15 §2.1）。
    /// <para>
    /// 取 FreeSql/SqlSugar 的单特性风格而非 EF 的多特性拆分，理由是 FreeSql 作者那条：
    /// "不用到处 using、不用回忆特性该用哪个名字"。参数名与两家保持同名以压低迁移成本。
    /// </para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
    public sealed class ColumnAttribute : Attribute
    {
        /// <summary>列名覆盖。缺省 = 属性名原样（恒等）。</summary>
        public string Name { get; set; }

        /// <summary>主键。**必须显式标**——D27 拍板不做 <c>Id</c> 自动识别（猜错的代价是 UPDATE 到非预期行）。</summary>
        public bool IsPrimary { get; set; }

        /// <summary>自增列（自增回填的目标列）。</summary>
        public bool IsIdentity { get; set; }

        /// <summary>单列唯一（服务 Upsert 冲突键校验）。</summary>
        public bool IsUnique { get; set; }

        /// <summary>
        /// 组合唯一分组名。**WaahDBL 自定义**（三家无统一方案）——
        /// 唯一约束在本框架里只有一个消费者：Upsert 的冲突键校验 + PG conflict target，
        /// 不做 CodeFirst 所以不需要索引的全部语义，一个分组名足够（V15 §2.1）。
        /// </summary>
        public string UniqueGroup { get; set; }

        /// <summary>可空（服务参数 DBNull 判定）。</summary>
        public bool IsNullable { get; set; }

        /// <summary>
        /// 字符串长度（服务参数声明，避免 <c>nvarchar(max)</c> 拖累索引）。
        /// <para>
        /// ⚠️ <b>它是「上限」，不是「提示」</b>（D191）：值的字符数（<c>byte[]</c> 是字节数）
        /// 超过声明长度时，<b>构建期抛</b>。此前的行为是交给驱动 —— 真库实测（五引擎，2026-11-09）
        /// SQL Server / PostgreSQL / Oracle / SQLite 会按它<b>静默截断</b>（34 字符的值只存进 10 个，
        /// 不报错），MySQL 忽略它。静默丢数据比报错更糟，故改为否决。
        /// </para>
        /// </summary>
        public int Length { get; set; }

        /// <summary>decimal 精度。缺省 (18,6)。</summary>
        public int Precision { get; set; }

        /// <summary>decimal 小数位。不给会让部分 ADO.NET 版本按 0 截断（V15 §2.4.1 坑 2）。</summary>
        public int Scale { get; set; }

        /// <summary>不参与映射（三家同名同义）。</summary>
        public bool IsIgnore { get; set; }

        /// <summary>
        /// 参数声明类型的<b>字符串逃生舱</b>（如 <c>varchar</c> / <c>nvarchar</c> / 遗留 <c>datetime</c>）。
        /// <para>
        /// <b>它现在真的生效</b>（D191，此前是「写了不生效也不报错」的死字段）：
        /// 值经 <see cref="ExplicitDbTypeMap"/> 映射成 <see cref="System.Data.DbType"/>，
        /// <b>优先于</b>白名单推导（<c>string</c> → <c>String</c> 只是缺省）。
        /// <c>varchar</c> → <c>AnsiString</c>、<c>nvarchar</c> → <c>String</c>、
        /// <c>decimal(18,6)</c> → <c>Decimal</c> + 精度/标度、<c>uniqueidentifier</c> → <c>Guid</c> …
        /// 也接受 <see cref="System.Data.DbType"/> 的枚举名（<c>AnsiString</c>）。
        /// </para>
        /// <para>
        /// <b>为什么要写它</b>：SQL Server 上「<c>varchar</c> 列 vs <c>nvarchar</c> 参数」
        /// 会把<b>列</b>隐式转成 <c>nvarchar</c> —— 索引失效、排序规则也跟着变。
        /// 声明成 <c>varchar</c>（<c>AnsiString</c>）才是同型比较。
        /// </para>
        /// <para>
        /// ⚠️ <b>不认识的名字、歧义名、与 <see cref="Length"/> 冲突、写在 <c>TimeSpan</c> 列上</b>
        /// 都在构建期抛（<c>Feature = "Column.DbType"</c>）—— 不静默退回白名单。
        /// 歧义名（<c>float</c> / <c>timestamp</c>）刻意不收：同一名字在不同方言上是不同类型。
        /// </para>
        /// <para>
        /// ⚠️ 它同时被<b>临时表 DDL</b> 原样使用（批量 Update/Delete 的 staging 列类型），
        /// 所以优先写 SQL 类型名（<c>varchar</c>）而不是枚举名（<c>AnsiString</c>）——
        /// 前者两种用途都成立。
        /// </para>
        /// </summary>
        public string DbType { get; set; }

        /// <summary>
        /// 把 <c>TimeSpan</c> 列按「时刻」语义绑定（<b>仅 SQL Server 有意义</b>，D180）。
        /// <para>
        /// <b>两种语义必须先选清楚</b>：<c>TimeSpan</c> 在 C# 里是<b>时长</b>（可负、可跨天），
        /// 而 SQL Server 的 <c>time</c> 是<b>一天之内的时刻</b>（00:00–23:59:59.9999999）。
        /// 本库默认按「时长」处理 —— 绑 <c>bigint</c>（<c>TimeSpan.Ticks</c>），
        /// 能表达 36 小时、负数、100ns 刻度，且可排序 / 可求和。
        /// </para>
        /// <para>
        /// 若你的列是生态惯用的 <c>time(7)</c>（EF Core 的默认映射），把这一位设为 <c>true</c>：
        /// 参数改按 <c>time</c> 绑定，并在<b>绑定期否决</b> 0–24 小时之外的值
        /// （否则驱动会抛一个看不出原因的 <c>OverflowException</c>）。
        /// </para>
        /// <para>
        /// ★ <b>忘了设这一位、而列是 <c>time(7)</c> 时会看到什么</b>（P37 记录，便于对号入座）：
        /// 执行期收到 SQL Server 的
        /// <c>Operand type clash: bigint is incompatible with time</c>
        /// （批量通道里是 <c>无法将数据源中类型为 Int64 的给定值 … 转换为类型 time</c>）。
        /// 遇到这句就是「列是时刻、属性却按时长绑定」—— 加这一位即可，不用改列类型。
        /// </para>
        /// <para>
        /// <b>只有 SQL Server 与 MySQL 之外要考虑这一位</b>：MySQL 的 <c>time</c> 本身就是
        /// 「时刻 + 时长」载体，设与不设都是同一个绑定（<b>无操作</b>）；
        /// PostgreSQL / Oracle / SQLite 设了会在绑定期抛 <c>NotSupportedException</c>，绝不静默忽略。
        /// </para>
        /// </summary>
        public bool StoreTimeSpanAsTime { get; set; }
    }
}
