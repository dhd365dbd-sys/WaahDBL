using System;
using System.Collections.Generic;

namespace WaahDBL.Metadata
{
    /// <summary>
    /// CAST 的目标种类（<b>方言中立</b>）。
    /// <para>
    /// 本枚举只回答「要转成哪一类」，<b>不回答「用哪个关键词」</b>——关键词由各 provider 自己持有
    /// （项目铁律：位管「能不能」、renderer 管「怎么写」）。
    /// </para>
    /// <para>
    /// ⚠️ 早期版本把 ANSI 关键词（含硬编码的 <c>VARCHAR(50)</c>）直接写在本文件里，
    /// 并假定「五库的 CAST 目标类型关键词基本一致（ANSI 标准）」。实测这是<b>错的</b>：
    /// MySQL 的 <c>CAST(expr AS type)</c> 允许类型里<b>没有 VARCHAR / BIT / INT / BIGINT / SMALLINT</b>；
    /// Oracle 无 BIGINT / DATETIME / BIT（ORA-00902）；PostgreSQL 无 DATETIME（要 TIMESTAMP），
    /// 且 BIT 是位串而不是布尔（要 BOOLEAN）。换言之那张表其实是「SQL Server 的映射表」。
    /// 完整矩阵与官方文档依据见 MyOrmDocs/02-Proposals/MyOrm-V30-Cast-Target-Type-Matrix.md。
    /// </para>
    /// </summary>
    public enum CastTargetKind
    {
        /// <summary>bool。</summary>
        Boolean = 0,

        /// <summary>string。</summary>
        String = 1,

        /// <summary>decimal。</summary>
        Decimal = 2,

        /// <summary>DateTime。</summary>
        DateTime = 3,

        /// <summary>short。</summary>
        Int16 = 4,

        /// <summary>int。</summary>
        Int32 = 5,

        /// <summary>long。</summary>
        Int64 = 6,

        /// <summary>float。</summary>
        Single = 7,

        /// <summary>double。</summary>
        Double = 8
    }

    /// <summary>
    /// CAST 目标的完整规格：种类 + 可选的长度/精度（主计划 §4.14.2）。
    /// <para>
    /// 由 <see cref="CastTypeMap.ResolveTarget"/> 从 <c>FunctionNode</c> 的 metaArguments 还原，
    /// 交给 provider 渲染成自己方言的类型关键词。
    /// </para>
    /// </summary>
    public sealed class CastTarget
    {
        /// <summary>构造目标规格。</summary>
        internal CastTarget(CastTargetKind kind, int? lengthOrPrecision, int? scale)
        {
            Kind = kind;
            LengthOrPrecision = lengthOrPrecision;
            Scale = scale;
        }

        /// <summary>目标种类。</summary>
        public CastTargetKind Kind { get; private set; }

        /// <summary>string 的长度，或 decimal 的精度；未指定为 null。</summary>
        public int? LengthOrPrecision { get; private set; }

        /// <summary>decimal 的小数位数；未指定为 null。</summary>
        public int? Scale { get; private set; }
    }

    /// <summary>
    /// CAST 目标类型白名单：CLR 类型 → <see cref="CastTargetKind"/>（主计划 §4.14.2）。
    /// <para>
    /// <b>白名单制</b>：表外类型一律构建期抛，不做隐式猜测——与 <see cref="TypeRegistry"/> 同一哲学。
    /// 不支持的类型（如 byte[]、Guid）在 CAST 语义下无意义，应走 Sql.Raw&lt;T&gt; 逃生舱。
    /// </para>
    /// </summary>
    public static class CastTypeMap
    {
        /// <summary>
        /// 白名单文案。五家 provider 的否决消息共用同一份，避免措辞漂移。
        /// </summary>
        public const string WhitelistText =
            "bool/decimal/DateTime/string/int/long/short/double/float";

        private static readonly Dictionary<Type, CastTargetKind> Map =
            new Dictionary<Type, CastTargetKind>
        {
            { typeof(bool), CastTargetKind.Boolean },
            { typeof(decimal), CastTargetKind.Decimal },
            { typeof(DateTime), CastTargetKind.DateTime },
            { typeof(string), CastTargetKind.String },
            { typeof(int), CastTargetKind.Int32 },
            { typeof(long), CastTargetKind.Int64 },
            { typeof(short), CastTargetKind.Int16 },
            { typeof(double), CastTargetKind.Double },
            { typeof(float), CastTargetKind.Single }
        };

        /// <summary>
        /// 解析 CLR 类型对应的目标种类。不在白名单返回 false。
        /// </summary>
        /// <param name="clrType">CLR 类型（可空类型会自动剥壳）。</param>
        /// <param name="kind">目标种类。</param>
        /// <returns>解析成功返回 true。</returns>
        public static bool TryResolve(Type clrType, out CastTargetKind kind)
        {
            kind = CastTargetKind.Boolean;

            if (clrType == null)
            {
                return false;
            }

            Type naked = TypeRegistry.StripNullable(clrType);
            return Map.TryGetValue(naked, out kind);
        }

        /// <summary>
        /// 从 <c>FunctionNode</c> 的 metaArguments 还原 CAST 目标规格。
        /// <para>
        /// meta 布局（由 <c>SqlExpressionTranslator.BuildCast</c> 写入）：
        /// <c>meta[0]</c> = 目标 CLR <see cref="Type"/>（必填）；
        /// <c>meta[1]</c> = 长度或精度（选填）；
        /// <c>meta[2]</c> = 小数位数（选填，仅 decimal）。
        /// </para>
        /// </summary>
        /// <param name="metaArguments">元数据实参。</param>
        /// <param name="dialectName">方言名，用于异常定位。</param>
        /// <returns>目标规格。</returns>
        /// <exception cref="NotSupportedException">类型不在白名单时抛。</exception>
        public static CastTarget ResolveTarget(IList<object> metaArguments, string dialectName)
        {
            CastTargetKind kind;
            if (metaArguments == null
                || metaArguments.Count == 0
                || !TryResolve(metaArguments[0] as Type, out kind))
            {
                throw new NotSupportedException(
                    "CAST 的目标类型不支持或未识别。仅支持白名单：" + WhitelistText
                    + "。白名单外的类型（如 JSON / GEOGRAPHY / UUID）请走 Sql.Raw<T> 逃生舱（T = 该值应有的类型）。",
                    "CAST",
                    dialectName,
                    null);
            }

            int? lengthOrPrecision = metaArguments.Count > 1 ? metaArguments[1] as int? : null;
            int? scale = metaArguments.Count > 2 ? metaArguments[2] as int? : null;

            return new CastTarget(kind, lengthOrPrecision, scale);
        }
    }
}
