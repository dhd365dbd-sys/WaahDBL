using System;
using System.Data;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 渲染产物中的一条参数规格。执行层（<c>CommandFactory</c>）按此创建 <c>DbParameter</c>，
    /// 不再回头去问表达式树或元数据。
    /// <para>
    /// <b>参数方向</b>（<see cref="Direction"/>）：默认 <see cref="ParameterDirection.Input"/>；
    /// 存储过程的 OUT / INOUT 用 <see cref="Output"/> / <see cref="InputOutput"/> /
    /// <see cref="ReturnValue"/> 构造，执行结束后框架会把驱动回填的值<b>写回
    /// <see cref="Value"/></b>，于是这一条规格既是入参声明、又是出参出口。
    /// </para>
    /// </summary>
    public sealed class ParameterSpec
    {
        /// <summary>参数全名（含方言前缀，如 <c>@p0</c>）。执行期直接用作参数名。</summary>
        public string Name { get; private set; }

        /// <summary>
        /// 参数值。
        /// <para>
        /// <b>输出参数执行后会被回写</b>：OUT / INOUT 的规格在执行完成（查询类是<b>读器关闭</b>）后，
        /// 值从驱动的 <c>DbParameter.Value</c> 拷回来，并且 <c>DBNull</c> 归一成 <c>null</c>
        /// （与事件参数里的参数快照口径一致：NULL 就是 null，不是 <c>DBNull</c>）。
        /// setter 是 <c>internal</c> 的 —— 规格是「声明」，调用方只读结果，不该回头改它。
        /// </para>
        /// </summary>
        public object Value { get; internal set; }

        /// <summary>声明类型。null = 交由 ADO.NET 按值推断。</summary>
        public DbType? DbType { get; private set; }

        /// <summary>
        /// 字符串长度 / 字节数组长度。
        /// <para>
        /// ⚠️ <b>变长类型的输出参数必须给</b>：驱动的输出缓冲区按它分配，不给就按 0 处理。
        /// SQL Server（<c>Microsoft.Data.SqlClient</c>）在绑参阶段就抛
        /// <c>Size 属性具有无效大小值 0</c>（实测 V80；不是静默截断）；
        /// 其余驱动要么报错、要么回写空值 —— 两种都算「OUT 参数拿不到值」。
        /// </para>
        /// </summary>
        public int? Size { get; private set; }

        /// <summary>decimal 精度。</summary>
        public byte? Precision { get; private set; }

        /// <summary>decimal 小数位。</summary>
        public byte? Scale { get; private set; }

        /// <summary>
        /// <b>声明时的 CLR 类型</b>（可为 null）。D183。
        /// <para>
        /// <b>为什么 <see cref="DbType"/> 不够</b>：它有两个盲区 ——
        /// ① <b>空值没有值类型可看</b>，而中立声明可能对目标方言是错的
        /// （<c>TimeSpan</c> 声明成 <c>Int64</c>，但 PG 要 <c>interval</c>、Oracle 要
        /// <c>INTERVAL DAY TO SECOND</c>、MySQL 要 <c>time</c>）；仅凭 <c>DbType.Int64</c>
        /// 又分不清「时长」和「整数」，一刀切放宽会把所有 <c>long?</c> 的 NULL 变成无类型。
        /// ② 用户自己写下的类型（<c>Sql.Param&lt;TimeSpan?&gt;(…)</c>）比值更准，框架不该去猜。
        /// </para>
        /// <para>
        /// 取值来自：实体列的 <c>ColumnInfo.ClrType</c>、<c>Sql.Param&lt;T&gt;</c> 的泛型实参，
        /// 或渲染层从 <c>ParamNode</c> 带下来的声明。
        /// </para>
        /// </summary>
        public Type ClrType { get; private set; }

        /// <summary>参数方向（输入 / 输出 / 输入输出 / 返回值）。</summary>
        public ParameterDirection Direction { get; private set; }

        /// <summary>
        /// <b>方言专有类型名</b>（逃生舱），如 <c>RefCursor</c>；null = 不用。
        /// <para>
        /// <b>为什么需要它</b>：<see cref="DbType"/> 是跨库公共枚举，表达不了 provider 专有类型 ——
        /// Oracle 的 <c>OracleDbType.RefCursor</c>、Npgsql 的 <c>NpgsqlDbType.Refcursor</c> 都没有对应值。
        /// 没有它，「存储过程返回结果集」在 Oracle / PostgreSQL 上<b>无法表达</b>（它们只能靠游标参数）。
        /// </para>
        /// <para>
        /// 取值由方言翻译（见 <see cref="IParameterTypeDialect"/>）；方言不认识这个名字 ⇒
        /// <b>构建期抛 <see cref="WaahDBL.NotSupportedException"/></b>，绝不悄悄当普通参数绑。
        /// </para>
        /// </summary>
        public string ProviderType { get; private set; }

        /// <summary>
        /// 构造<b>输入</b>参数规格（等价于 <see cref="Direction"/> = <see cref="ParameterDirection.Input"/>）。
        /// </summary>
        /// <param name="name">参数全名（含前缀）。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">声明类型。</param>
        /// <param name="size">字符串长度。</param>
        /// <param name="precision">decimal 精度。</param>
        /// <param name="scale">decimal 小数位。</param>
        /// <param name="clrType">
        /// 声明时的 CLR 类型（D183，可为 null）。<b>空值时最需要它</b> —— 没有值类型可看，
        /// 而中立声明可能对目标方言是错的（<c>TimeSpan</c> 声明成 <c>Int64</c>，PG 却要 <c>interval</c>）。
        /// </param>
        public ParameterSpec(
            string name, object value, DbType? dbType, int? size, byte? precision, byte? scale,
            Type clrType = null)
            : this(name, value, dbType, size, precision, scale, ParameterDirection.Input, null, clrType)
        {
        }

        /// <summary>
        /// 构造任意方向的参数规格。
        /// </summary>
        /// <param name="name">参数全名（含前缀）。</param>
        /// <param name="value">
        /// 参数值。OUT 方向可为 null（也会被绑成 <c>DBNull</c>）；INOUT 方向为「进去时的值」。
        /// </param>
        /// <param name="dbType">声明类型。</param>
        /// <param name="size">字符串长度（变长类型的输出参数<b>必须给</b>）。</param>
        /// <param name="precision">decimal 精度。</param>
        /// <param name="scale">decimal 小数位。</param>
        /// <param name="direction">参数方向。</param>
        public ParameterSpec(
            string name, object value, DbType? dbType, int? size, byte? precision, byte? scale,
            ParameterDirection direction)
            : this(name, value, dbType, size, precision, scale, direction, null)
        {
        }

        /// <summary>
        /// 构造任意方向 + <b>方言专有类型</b>的参数规格。
        /// </summary>
        /// <param name="name">参数全名（含前缀）。</param>
        /// <param name="value">参数值（OUT 可为 null；INOUT 为进去时的值）。</param>
        /// <param name="dbType">公共声明类型；用专有类型时可传 null。</param>
        /// <param name="size">字符串长度（变长类型的输出参数必须给）。</param>
        /// <param name="precision">decimal 精度。</param>
        /// <param name="scale">decimal 小数位。</param>
        /// <param name="direction">参数方向。</param>
        /// <param name="providerType">方言专有类型名（如 <c>RefCursor</c>）；null = 不用。</param>
        public ParameterSpec(
            string name, object value, DbType? dbType, int? size, byte? precision, byte? scale,
            ParameterDirection direction, string providerType)
            : this(name, value, dbType, size, precision, scale, direction, providerType, null)
        {
        }

        /// <summary>
        /// 构造任意方向 + 方言专有类型 + <b>声明 CLR 类型</b>的参数规格（D183）。
        /// </summary>
        /// <param name="name">参数全名（含前缀）。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">公共声明类型；用专有类型 / 空值时可传 null。</param>
        /// <param name="size">字符串长度。</param>
        /// <param name="precision">decimal 精度。</param>
        /// <param name="scale">decimal 小数位。</param>
        /// <param name="direction">参数方向。</param>
        /// <param name="providerType">方言专有类型名；null = 不用。</param>
        /// <param name="clrType">声明时的 CLR 类型；null = 未声明（按值推断）。</param>
        public ParameterSpec(
            string name, object value, DbType? dbType, int? size, byte? precision, byte? scale,
            ParameterDirection direction, string providerType, Type clrType)
        {
            Name = name;
            Value = value;
            DbType = dbType;
            Size = size;
            Precision = precision;
            Scale = scale;
            Direction = direction;
            ProviderType = providerType;
            ClrType = clrType;
        }

        /// <summary>输入参数（最常用形态的简写）。</summary>
        /// <param name="name">参数名（可带 <c>@</c> / <c>:</c>，执行期统一按方言前缀）。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">声明类型（可为 null，交给 ADO.NET 推断）。</param>
        /// <param name="size">字符串长度。</param>
        /// <returns>参数规格。</returns>
        public static ParameterSpec Input(string name, object value, DbType? dbType = null, int? size = null)
        {
            return new ParameterSpec(name, value, dbType, size, null, null, ParameterDirection.Input);
        }

        /// <summary>
        /// 输出参数（存储过程的 <c>OUTPUT</c>）：执行后从 <see cref="Value"/> 读结果。
        /// <para>
        /// <b>为什么 <paramref name="dbType"/> 是必填</b>：输出参数没有「值」可供推断 ——
        /// 不给类型，驱动只能猜（多数退化成 <c>nvarchar</c>），拿到的是被转坏的值。
        /// 变长的字符串 / 字节数组还<b>必须</b>给 <paramref name="size"/>，否则回写成空。
        /// </para>
        /// </summary>
        /// <param name="name">参数名。</param>
        /// <param name="dbType">声明类型（必填）。</param>
        /// <param name="size">字符串长度（变长类型必填）。</param>
        /// <param name="precision">decimal 精度。</param>
        /// <param name="scale">decimal 小数位。</param>
        /// <returns>参数规格（<see cref="ParameterDirection.Output"/>）。</returns>
        public static ParameterSpec Output(
            string name, DbType dbType, int? size = null, byte? precision = null, byte? scale = null)
        {
            return new ParameterSpec(name, null, dbType, size, precision, scale, ParameterDirection.Output);
        }

        /// <summary>
        /// 输入输出参数（存储过程的 <c>INOUT</c>）：进去时的值取 <paramref name="value"/>，
        /// 执行后从 <see cref="Value"/> 读结果。
        /// </summary>
        /// <param name="name">参数名。</param>
        /// <param name="value">进去时的值。</param>
        /// <param name="dbType">声明类型（必填，理由同 <see cref="Output"/>）。</param>
        /// <param name="size">字符串长度（变长类型必填）。</param>
        /// <returns>参数规格（<see cref="ParameterDirection.InputOutput"/>）。</returns>
        public static ParameterSpec InputOutput(
            string name, object value, DbType dbType, int? size = null)
        {
            return new ParameterSpec(name, value, dbType, size, null, null, ParameterDirection.InputOutput);
        }

        /// <summary>
        /// 存储过程<b>返回值</b>（<c>RETURN</c>，SQL Server 的 <c>@RETURN_VALUE</c>）。
        /// <para>只有 SQL Server 支持；其余驱动会忽略或拒绝，别指望它能跨库。</para>
        /// </summary>
        /// <param name="name">参数名（通常 <c>@RETURN_VALUE</c>）。</param>
        /// <param name="dbType">声明类型（必填）。</param>
        /// <returns>参数规格（<see cref="ParameterDirection.ReturnValue"/>）。</returns>
        public static ParameterSpec ReturnValue(string name = "@RETURN_VALUE", DbType dbType = System.Data.DbType.Int32)
        {
            return new ParameterSpec(name, null, dbType, null, null, null, ParameterDirection.ReturnValue);
        }

        /// <summary>
        /// <b>输出游标</b>（Oracle 的 <c>OUT SYS_REFCURSOR</c>）。
        /// <para>
        /// 用法：<c>db.Ado.ExecuteReader(CommandType.StoredProcedure, "pkg.proc", 
        /// ParameterSpec.Input("@a", 1, DbType.Int32), ParameterSpec.Cursor("@cur"))</c>。
        /// 返回的读器就是这个游标的结果集（Oracle 上 <c>ExecuteReader</c> 直接给）。
        /// </para>
        /// <para>
        /// PostgreSQL 的 <c>refcursor</c> 语义不同（要 <c>INOUT</c> + 传入游标名，再 <c>FETCH</c>），
        /// 用 <see cref="Cursor(string, string)"/> 那个重载。
        /// </para>
        /// </summary>
        /// <param name="name">游标参数名。</param>
        /// <returns>参数规格（<see cref="ParameterDirection.Output"/>，专有类型 <c>RefCursor</c>）。</returns>
        public static ParameterSpec Cursor(string name)
        {
            return new ParameterSpec(name, null, null, null, null, null, ParameterDirection.Output, "RefCursor");
        }

        /// <summary>
        /// <b>输入输出游标</b>（PostgreSQL 的 <c>INOUT refcursor</c>）：进去时传游标名，出来后用它 FETCH。
        /// <para>
        /// PostgreSQL 的游标活在<b>事务内</b>：必须在同一个事务里
        /// <c>CALL proc(@cur)</c> → <c>FETCH ALL FROM cur</c>，否则游标已随事务结束失效。
        /// </para>
        /// </summary>
        /// <param name="name">游标参数名（如 <c>@cur</c>）。</param>
        /// <param name="cursorName">游标名（PG 侧用它 FETCH，通常与参数名同形）。</param>
        /// <returns>参数规格（<see cref="ParameterDirection.InputOutput"/>，专有类型 <c>RefCursor</c>）。</returns>
        public static ParameterSpec Cursor(string name, string cursorName)
        {
            return new ParameterSpec(
                name, cursorName, null, null, null, null, ParameterDirection.InputOutput, "RefCursor");
        }

        /// <summary>诊断用文本：<c>@name(Output, Int32, size=50) = value</c>。</summary>
        /// <returns>参数规格的文本形态。</returns>
        public override string ToString()
        {
            string text = Name + "(" + Direction;
            if (DbType.HasValue)
            {
                text += ", " + DbType.Value;
            }

            if (!string.IsNullOrEmpty(ProviderType))
            {
                text += ", " + ProviderType;
            }

            if (Size.HasValue)
            {
                text += ", size=" + Size.Value;
            }

            return text + ") = " + (Value == null ? "NULL" : Value);
        }
    }
}
