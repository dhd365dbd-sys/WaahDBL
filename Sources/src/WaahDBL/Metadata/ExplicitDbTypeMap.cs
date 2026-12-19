using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;

namespace WaahDBL.Metadata
{
    /// <summary>
    /// <c>[Column(DbType = "…")]</c> 的<b>类型串 → <see cref="DbType"/></b> 映射（D191）。
    /// <para>
    /// <b>为什么需要它</b>：这个属性是「参数声明类型的字符串逃生舱」，但在此之前<b>核心从未读过它</b>
    /// （<c>ParameterCollector</c> 里**曾经**只有一句 TODO，本类就是它的实现）—— 于是 <c>[Column(DbType = "varchar")]</c>
    /// 写了不生效、也不报错，静默退回白名单推导（<c>string</c> → <c>DbType.String</c>）。
    /// 真库实测（2026-11-09，五引擎）：<c>varchar</c> / <c>varchar(50)</c> / <c>citext</c> / 未声明
    /// <b>四种写法的参数声明类型完全一样</b>（都是 <c>String</c>），用户没有任何办法发现它没生效。
    /// </para>
    /// <para>
    /// <b>为什么不放在 provider 的 TypeMapper 里</b>：<see cref="DbType"/> 是 <c>System.Data</c> 的
    /// 公共枚举，与驱动无关（D37：核心包 0 驱动依赖）。SQL 类型名到它的映射同样与驱动无关；
    /// 真正的「驱动专有类型」（<c>OracleDbType.RefCursor</c> 之类）才该留在 provider。
    /// </para>
    /// <para>
    /// <b>刻意不收录的歧义名</b>：<c>float</c>（SQL Server 是双精度、MySQL 是单精度）、
    /// <c>timestamp</c>（SQL Server 是 rowversion 字节串、PG/Oracle 是日期时间）——
    /// 猜错的代价是静默改变参数类型，所以宁可直接报错让人写明确的名字。
    /// </para>
    /// </summary>
    internal static class ExplicitDbTypeMap
    {
        /// <summary>
        /// 类型名 → <see cref="DbType"/>。键已归一（小写、去空格与下划线）。
        /// <para>
        /// 覆盖五方言的常用标量名；同义名并列写（<c>int</c> / <c>integer</c> / <c>int4</c>）。
        /// </para>
        /// </summary>
        private static readonly Dictionary<string, DbType> Map =
            new Dictionary<string, DbType>(StringComparer.OrdinalIgnoreCase)
            {
                // ── 变长字符串（非 Unicode）──
                // 「varchar → AnsiString」是本属性存在的首要理由：SQL Server 上把 varchar 列
                // 与 nvarchar 参数比较会隐式把**列**转成 nvarchar（索引失效），声明成 AnsiString
                // 才是同一类型比较。
                { "varchar", DbType.AnsiString },
                { "varchar2", DbType.AnsiString },
                { "text", DbType.AnsiString },
                { "tinytext", DbType.AnsiString },
                { "mediumtext", DbType.AnsiString },
                { "longtext", DbType.AnsiString },
                { "clob", DbType.AnsiString },
                { "longvarchar", DbType.AnsiString },

                // ── 变长字符串（Unicode）──
                { "nvarchar", DbType.String },
                { "nvarchar2", DbType.String },
                { "ntext", DbType.String },
                { "nclob", DbType.String },
                { "citext", DbType.String },
                { "string", DbType.String },
                { "json", DbType.String },
                { "jsonb", DbType.String },
                { "xml", DbType.String },

                // ── 定长字符串 ──
                { "char", DbType.AnsiStringFixedLength },
                { "bpchar", DbType.AnsiStringFixedLength },
                { "nchar", DbType.StringFixedLength },

                // ── 整数 ──
                { "int", DbType.Int32 },
                { "integer", DbType.Int32 },
                { "int4", DbType.Int32 },
                { "int32", DbType.Int32 },
                { "mediumint", DbType.Int32 },
                { "serial", DbType.Int32 },
                { "serial4", DbType.Int32 },
                { "bigint", DbType.Int64 },
                { "int8", DbType.Int64 },
                { "int64", DbType.Int64 },
                { "long", DbType.Int64 },
                { "serial8", DbType.Int64 },
                { "bigserial", DbType.Int64 },
                { "smallint", DbType.Int16 },
                { "int2", DbType.Int16 },
                { "int16", DbType.Int16 },
                // tinyint：SQL Server 是 0–255、MySQL 是有符号 −128–127 ⇒ 取 Int16 两家都装得下。
                { "tinyint", DbType.Int16 },

                // ── 布尔 ──
                { "bit", DbType.Boolean },
                { "bool", DbType.Boolean },
                { "boolean", DbType.Boolean },

                // ── 小数 / 货币 ──
                { "decimal", DbType.Decimal },
                { "dec", DbType.Decimal },
                { "numeric", DbType.Decimal },
                { "number", DbType.Decimal },
                { "money", DbType.Currency },
                { "smallmoney", DbType.Currency },
                { "real", DbType.Single },
                { "float4", DbType.Single },
                { "double", DbType.Double },
                { "doubleprecision", DbType.Double },
                { "float8", DbType.Double },
                { "binarydouble", DbType.Double },

                // ── 日期 / 时间 ──
                { "date", DbType.Date },
                { "time", DbType.Time },
                { "datetime", DbType.DateTime },
                { "smalldatetime", DbType.DateTime },
                { "datetime2", DbType.DateTime2 },
                { "datetimeoffset", DbType.DateTimeOffset },
                { "timestamptz", DbType.DateTimeOffset },
                { "timestampwithtimezone", DbType.DateTimeOffset },

                // ── 二进制 ──
                { "varbinary", DbType.Binary },
                { "binary", DbType.Binary },
                { "blob", DbType.Binary },
                { "tinyblob", DbType.Binary },
                { "mediumblob", DbType.Binary },
                { "longblob", DbType.Binary },
                { "bytea", DbType.Binary },
                { "image", DbType.Binary },
                { "raw", DbType.Binary },
                { "longraw", DbType.Binary },

                // ── 其它 ──
                { "uniqueidentifier", DbType.Guid },
                { "uuid", DbType.Guid }
            };

        /// <summary>
        /// 解析类型串。成功返回 <see cref="DbType"/>，并把类型串里写的长度 / 精度 / 标度
        /// 补进 <paramref name="size"/> / <paramref name="precision"/> / <paramref name="scale"/>
        /// （<b>只填空位</b>；与已显式给出的值冲突时抛）。
        /// </summary>
        /// <param name="text">属性上的原始串（如 <c>varchar(50)</c> / <c>decimal(18,6)</c> / <c>AnsiString</c>）。</param>
        /// <param name="columnName">列名（只用于报错定位）。</param>
        /// <param name="size">字符串长度（输入 = 已声明值，输出 = 补全后的值）。</param>
        /// <param name="precision">decimal 精度。</param>
        /// <param name="scale">decimal 标度。</param>
        /// <returns>该列参数应声明的 <see cref="DbType"/>。</returns>
        /// <exception cref="NotSupportedException">类型名不认识、歧义被人为拼错、或长度/精度自相矛盾。</exception>
        internal static DbType Resolve(
            string text, string columnName, ref int? size, ref byte? precision, ref byte? scale)
        {
            string raw = text == null ? string.Empty : text.Trim();
            int paren = raw.IndexOf('(');
            string baseName = (paren < 0 ? raw : raw.Substring(0, paren)).Trim();

            if (baseName.Length == 0)
            {
                throw Build(
                    "列 " + columnName + " 的 [Column(DbType = \"" + raw + "\")] 是空的。"
                    + "要么写上类型名（如 \"varchar\" / \"nvarchar\"），要么删掉这个属性走白名单推导。");
            }

            DbType dbType;
            if (!Map.TryGetValue(Normalize(baseName), out dbType))
            {
                // 再试一次「DbType 枚举名」——用户可以直接写 AnsiString / DateTime2 这类名字。
                // ⚠️ 这类写法只影响**参数绑定**；临时表 DDL 会原样拼进 CREATE TABLE，故它只适合
                //    用在真正的主表列上（[Column(DbType = "varchar")] 这种 SQL 类型名两种用途通用）。
                DbType parsed;
                if (!Enum.TryParse(baseName, true, out parsed) || parsed == DbType.Object)
                {
                    throw Build(
                        "列 " + columnName + " 的 [Column(DbType = \"" + raw + "\")] 不认识 “" + baseName + "”。"
                        + "可用写法：① 常见 SQL 类型名（varchar / nvarchar / char / nchar / text / clob /"
                        + " int / bigint / smallint / decimal / numeric / number / money / real / double /"
                        + " bit / bool / date / time / datetime / datetime2 / datetimeoffset /"
                        + " uniqueidentifier / uuid / varbinary / binary / blob / bytea …）；"
                        + "② System.Data.DbType 的枚举名（AnsiString / String / Decimal / DateTime2 …）。"
                        + "★ 刻意不收 float 与 timestamp：前者在 SQL Server 是双精度、MySQL 是单精度，"
                        + "后者在 SQL Server 是 rowversion 字节串、在 PG/Oracle 是日期时间 —— 猜错会静默改类型，"
                        + "请改写成无歧义的名字（double / real、datetime2 / datetimeoffset）。");
                }

                dbType = parsed;
            }

            List<int> arguments = ParseArguments(raw, paren);
            ApplyArguments(dbType, arguments, columnName, raw, ref size, ref precision, ref scale);

            return dbType;
        }

        /// <summary>
        /// 把类型串括号里的数字补进长度 / 精度（只填空位，冲突则抛）。
        /// <para>
        /// 判据按<b>解析出的 <see cref="DbType"/></b> 而不是类型名：小数类取「精度, 标度」，
        /// 其余取「长度」。所以 <c>decimal(18,6)</c> 与 <c>varchar(50)</c> 用同一段代码，
        /// 不会互相串味。
        /// </para>
        /// </summary>
        private static void ApplyArguments(
            DbType dbType, List<int> arguments, string columnName, string raw,
            ref int? size, ref byte? precision, ref byte? scale)
        {
            if (arguments.Count == 0)
            {
                return;
            }

            bool isDecimal = dbType == DbType.Decimal || dbType == DbType.Currency
                || dbType == DbType.VarNumeric;

            if (isDecimal)
            {
                int declaredPrecision = arguments[0];
                if (declaredPrecision <= 0 || declaredPrecision > 38)
                {
                    throw Build(
                        "列 " + columnName + " 的 [Column(DbType = \"" + raw + "\")] 精度是 "
                        + declaredPrecision + "，超出 1–38 的范围。");
                }

                if (precision.HasValue && precision.Value != declaredPrecision)
                {
                    throw Build(
                        "列 " + columnName + " 的长度/精度声明自相矛盾：[Column(Precision = "
                        + precision.Value + ")] 与 [Column(DbType = \"" + raw + "\")] 里的 "
                        + declaredPrecision + " 不一致。删掉其中一个 —— 本库不替你猜哪个是对的。");
                }

                precision = (byte)declaredPrecision;

                if (arguments.Count > 1)
                {
                    int declaredScale = arguments[1];
                    if (declaredScale < 0 || declaredScale > declaredPrecision)
                    {
                        throw Build(
                            "列 " + columnName + " 的 [Column(DbType = \"" + raw + "\")] 标度是 "
                            + declaredScale + "，必须在 0–" + declaredPrecision + " 之间。");
                    }

                    if (scale.HasValue && scale.Value != declaredScale)
                    {
                        throw Build(
                            "列 " + columnName + " 的长度/精度声明自相矛盾：[Column(Scale = "
                            + scale.Value + ")] 与 [Column(DbType = \"" + raw + "\")] 里的 "
                            + declaredScale + " 不一致。删掉其中一个 —— 本库不替你猜哪个是对的。");
                    }

                    scale = (byte)declaredScale;
                }

                return;
            }

            int declaredSize = arguments[0];
            if (declaredSize <= 0)
            {
                return;
            }

            if (size.HasValue && size.Value != declaredSize)
            {
                throw Build(
                    "列 " + columnName + " 的长度声明自相矛盾：[Column(Length = " + size.Value
                    + ")] 与 [Column(DbType = \"" + raw + "\")] 里的 " + declaredSize
                    + " 不一致。删掉其中一个 —— 本库不替你猜哪个是对的。");
            }

            size = declaredSize;
        }

        /// <summary>
        /// 取括号里的整数（<c>varchar(50)</c> → [50]；<c>numeric(10, 2)</c> → [10, 2]）。
        /// <para>
        /// 允许后缀单位（Oracle 的 <c>VARCHAR2(50 CHAR)</c> / <c>VARCHAR2(50 BYTE)</c>）——
        /// 单位不参与映射，只取数字。
        /// </para>
        /// </summary>
        private static List<int> ParseArguments(string raw, int paren)
        {
            List<int> numbers = new List<int>(2);
            if (paren < 0)
            {
                return numbers;
            }

            int close = raw.IndexOf(')', paren + 1);
            string inner = close < 0
                ? raw.Substring(paren + 1)
                : raw.Substring(paren + 1, close - paren - 1);

            string[] parts = inner.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                int end = 0;
                while (end < part.Length && part[end] >= '0' && part[end] <= '9')
                {
                    end++;
                }

                if (end == 0)
                {
                    // 第一个不是数字 ⇒ 整个括号不是「长度/精度」（比如 varchar(max)）。
                    if (i == 0)
                    {
                        return new List<int>();
                    }

                    continue;
                }

                int value;
                if (int.TryParse(
                    part.Substring(0, end), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                {
                    numbers.Add(value);
                }
            }

            return numbers;
        }

        /// <summary>归一键：小写、去掉空格 / 下划线（<c>double precision</c> → <c>doubleprecision</c>）。</summary>
        private static string Normalize(string name)
        {
            char[] buffer = new char[name.Length];
            int length = 0;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c == ' ' || c == '_')
                {
                    continue;
                }

                buffer[length++] = char.ToLowerInvariant(c);
            }

            return new string(buffer, 0, length);
        }

        /// <summary>统一的报错口径：能力名固定为 <c>Column.DbType</c>，便于测试精确断言。</summary>
        private static NotSupportedException Build(string message)
        {
            return new NotSupportedException(message, "Column.DbType", null, null);
        }
    }
}
