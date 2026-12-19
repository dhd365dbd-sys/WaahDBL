using System;
using WaahDBL.Metadata;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>原生批量通道的值归一</b>（D184）：把「CLR 属性值」换成「目标库载体值」。
    /// <para>
    /// <b>为什么批量通道需要单独一层</b>：它<b>不经过</b> <c>ParameterBinder</c> ——
    /// Oracle 走数组绑定、PG 走 <c>COPY … FORMAT BINARY</c>、SS / MySQL 走 <c>DataTable</c>。
    /// 于是「单行能写、批量写不进去」这类分叉全在这里发生（真库实测）：
    /// </para>
    /// <list type="bullet">
    /// <item><c>uint</c>：SS <c>SqlBulkCopy</c> 不接受 <c>uint</c> 列（「无法转换」）、
    /// Npgsql 的 COPY 也不认 <c>uint</c> 作 <c>bigint</c>、MySQL 的 LOAD DATA 更狠
    /// —— <b>复制 5 行、插入 0 行</b>（靠行数校验才发现，不是静默）。</item>
    /// <item><c>TimeSpan</c> / <c>DateTimeOffset</c>：四家原生通道<b>全都不支持</b>
    /// （D184 实测，仍未支持；本类的形态就是为将来那一步预留的挂点）。</item>
    /// </list>
    /// <para>
    /// <b>用在哪三条调用点</b>：PG 的 <c>COPY … FORMAT BINARY</c>（<c>importer.Write(value, NpgsqlDbType)</c>
    /// 严格按 CLR 类型编码 —— <b>唯一的「去掉它会真的写不进去」的地方</b>，真库实测）、
    /// PG 的 staging 通道（批量 UPDATE/DELETE），以及 Oracle 的数组绑定
    /// （那里的元素类型被我们声明成 <c>long</c>，值必须与之匹配；<c>Array.SetValue</c> 虽然会隐式转换，
    /// 但「声明的类型」与「塞进去的值」同型才是不依赖运行时宽容度的写法）。
    /// <b>SS / MySQL 不走这里</b>：它们的 <c>DataTable</c> 列类型取自属性类型、值由 <c>DataRow</c>
    /// 自行转换 —— 真库实测这两家直接收 <c>uint</c>（含 <c>uint.MaxValue</c>），
    /// 在这里再转一次只是「转过去再转回来」，属无意义的代码。
    /// </para>
    /// <para>
    /// <b>为什么放在 <c>src/Shared</c></b>：本文件被源码链接进各 provider（<c>Compile Include="..\Shared\**"</c>），
    /// 因此不需要把它抬成 Core 的公开 API —— 归一规则是<b>provider 侧的实现细节</b>，
    /// 而「口径必须一致」这件事靠<b>同一份源码</b>保证，不靠文档。
    /// </para>
    /// </summary>
    internal static class BulkValueNormalizer
    {
        /// <summary>
        /// 把实体值换成载体值。<b>不认识的值原样返回</b>（不猜、不转换）。
        /// <para>
        /// 目前只有一条规则：<c>uint</c> → <c>long</c>。
        /// 依据是真库实测 —— <c>uint</c> 的最大值 4294967295 用 <c>long</c> 装无损，
        /// 而四家驱动对 <c>uint</c> 的支持参差不齐（SS 直接拒、Npgsql 拒、MySQL 静默 0 行）。
        /// 列的载体统一为 <c>bigint</c> / <c>NUMBER(19)</c> / <c>INTEGER</c>，与单行通道一致。
        /// </para>
        /// </summary>
        /// <param name="value">实体属性值（可为 null / <c>DBNull</c>）。</param>
        /// <returns>载体值。</returns>
        internal static object Normalize(object value)
        {
            if (value == null || value == DBNull.Value)
            {
                return value;
            }

            if (value.GetType() == typeof(uint))
            {
                // long 装得下 uint 全域（0–4294967295），与 ParameterBinder 的写法逐字相同。
                return (long)(uint)value;
            }

            if (value.GetType() == typeof(byte) || value.GetType() == typeof(sbyte)
                || value.GetType() == typeof(ushort))
            {
                // 窄整数（P37）：与单行通道同载体（int）。原生通道的 DataTable / COPY / 数组
                // 同样不接受 UInt16 / SByte 列，必须在写之前换掉。
                return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
            }

            if (value.GetType() == typeof(ulong))
            {
                // ulong 的载体是 decimal（20 位）：原生通道的列类型是 decimal(20,0) / NUMBER(20) /
                // NUMERIC(20,0)，与单行通道一致。装进 long 会溢出（ulong.MaxValue 有 20 位）。
                return (decimal)(ulong)value;
            }

            // ★ <b>DateTime.Kind 抹平</b>（P43）：与单行通道的 <c>ParameterBinder</c> ② 逐字同语义 ——
            //   只换标记、不动刻度（<c>SpecifyKind</c>，不是 <c>ToUniversalTime</c>）。
            //   <b>为什么批量通道非要单独做一次</b>：<c>ParameterBinder</c> 只服务参数化通道；
            //   PG 的 <c>COPY … FORMAT BINARY</c> 把值直接交给 <c>NpgsqlBinaryImporter.Write</c>，
            //   它按 <c>Kind</c> 严格校验：<c>Kind=Local</c> 写 <c>timestamp</c> 直接抛
            //   「Cannot write DateTime with Kind=Local to PostgreSQL type 'timestamp without time zone'」。
            //   于是 <c>DateTime.Now</c> 的实体「单行能插、批量必炸」—— 而批量恰恰是大批量导入才走的路。
            //   同一段还被 <c>IUpdateDeleteBulkDialect</c> / <c>IUpsertBulkDialect</c> 复用，
            //   所以批量 UPDATE / DELETE / Upsert 也一并修好。
            if (value.GetType() == typeof(DateTime))
            {
                // 已经是 Unspecified 就原样返回（不重新装箱）：与 ParameterBinder 同口径 ——
                // 「没有发生转换」本身是可断言的信号。
                DateTime stamp = (DateTime)value;
                if (stamp.Kind != DateTimeKind.Unspecified)
                {
                    return DateTime.SpecifyKind(stamp, DateTimeKind.Unspecified);
                }

                return value;
            }

            return value;
        }

        /// <summary>
        /// <b>带值转换器的归一</b>（D342）：先按列的 <c>[ValueConverter]</c> 转成 provider 值，
        /// 再做原有的载体归一。
        /// <para>
        /// <b>为什么现在才做</b>：D341 先把 5 家的取值收口到本类，才让这一处改动覆盖全部通道。
        /// 在收口之前要改 5 个 provider 各自的取值循环 —— 那就是 P-01 的形状。
        /// </para>
        /// <para>
        /// ★ <b>改类型的转换器也支持</b>（D358）：前提是 provider 的<b>列类型也取
        /// <c>ColumnInfo.ProviderType</c></b>，而不是 <c>ClrType</c> —— 值按 provider 类型、
        /// 列按模型类型，两者错位就会在 <c>Rows.Add</c> / <c>Array.SetValue</c> 处抛
        /// （<c>string → byte[]</c> 曾是这种情况）。五家 provider 的取值与列类型已同口径。
        /// </para>
        /// <para>
        /// ★ <b>新增批量通道必须经过本方法</b>：这里是原生通道应用转换器的唯一入口，
        /// 绕过它就等于静默丢转换器（P37 记录的那类缺陷）。
        /// </para>
        /// <para>
        /// 与 <c>ParameterCollector</c> 的同名逻辑（D289）逐字同口径：
        /// 函数体第一句都是 <c>column.ToProviderValue(value)</c>，null 已在里面处理。
        /// </para>
        /// </summary>
        internal static object Normalize(ColumnInfo column, object value)
        {
            // ★ 用<b>公共接口</b> <c>IValueConverter.ToProvider</c>，不用
            //   <c>ColumnInfo.ToProviderValue</c> —— 后者是 internal，
            //   而本文件被<b>源码链接</b>进 5 个 provider 程序集，看不到 WaahDBL 的 internal 成员。
            //   代价：接口的 <c>ToProvider</c> 不做 null 判（强转在泛型实现里），
            //   所以 null / DBNull 必须在这里先挡掉。
            if (column != null && column.Converter != null
                && value != null && value != DBNull.Value)
            {
                value = column.Converter.ToProvider(value);
            }

            return Normalize(value);
        }

        /// <summary>
        /// <b>值的载体类型</b>（D341）—— <see cref="Normalize(object)"/> 会把这个 CLR 类型换成哪个。
        /// <para>
        /// <b>为什么需要它</b>：<c>DataTable</c> 的列类型必须在**取值之前**就定下来
        /// （<c>DataTable.Columns.Add</c>），而 <see cref="Normalize(object)"/> 只改值。
        /// 两者不一致就是 <c>Rows.Add</c> 抛「类型不匹配」——
        /// 所以 SS / MySQL 的 <c>DataTable</c> 路径必须<b>同时</b>用这两个方法。
        /// </para>
        /// <para>
        /// ★ 与 <see cref="Normalize(object)"/> <b>必须同步改</b>：这里多一个归一分支，
        /// 那边就要多一个 case，否则列类型与值又对不上。
        /// </para>
        /// </summary>
        internal static Type NormalizeType(Type clrType)
        {
            if (clrType == null || clrType == typeof(DBNull))
            {
                return typeof(object);
            }

            Type underlying = Nullable.GetUnderlyingType(clrType) ?? clrType;

            if (underlying == typeof(uint))
            {
                return typeof(long);
            }

            if (underlying == typeof(byte) || underlying == typeof(sbyte) || underlying == typeof(ushort))
            {
                return typeof(int);
            }

            if (underlying == typeof(ulong))
            {
                return typeof(decimal);
            }

            return clrType;
        }
    }
}
