using System;
using System.Collections.Generic;
using System.Data;

namespace WaahDBL.Metadata
{
    /// <summary>
    /// CLR 类型 → ADO.NET <see cref="DbType"/> 的白名单映射（V15 §2.4）。
    /// <para>
    /// <b>白名单制</b>：表外类型一律构建期抛，不做隐式转换猜测——
    /// 猜错的形态是"某库上能跑、另一库上静默截断"，属于最贵的一类错误。
    /// </para>
    /// </summary>
    public static class TypeRegistry
    {
        /// <summary>
        /// 白名单表：V15 §2.4 的 12 个 CLR 类型 + D180 的 <c>TimeSpan</c>/<c>DateTimeOffset</c>
        /// + D182 的 <c>DateOnly</c>/<c>TimeOnly</c>（共 16 项）。
        /// </summary>
        private static readonly Dictionary<Type, DbType> Map = new Dictionary<Type, DbType>
        {
            { typeof(bool), DbType.Boolean },
            { typeof(Guid), DbType.Guid },
            { typeof(decimal), DbType.Decimal },
            { typeof(DateTime), DbType.DateTime2 },
            { typeof(byte[]), DbType.Binary },
            { typeof(string), DbType.String },
            { typeof(int), DbType.Int32 },
            { typeof(long), DbType.Int64 },
            { typeof(short), DbType.Int16 },
            { typeof(double), DbType.Double },
            { typeof(float), DbType.Single },

            // ★ D180：时长与带偏移时间。
            //   TimeSpan 的**中性声明**取 Int64（ticks）——SQL Server / SQLite 就是这个存储形态；
            //   PG / Oracle / MySQL 有原生时长类型，由 ParameterBinder 按方言改写（见那里的说明）。
            //   DateTimeOffset 取 DateTimeOffset；PG / MySQL 需要按 UTC 归一，同样在 ParameterBinder 里做。
            { typeof(TimeSpan), DbType.Int64 },
            { typeof(DateTimeOffset), DbType.DateTimeOffset },

            // ★ D182：日期 / 时刻（.NET 6 起替代「用 DateTime 表达只有日期 / 只有时间」）。
            //   中性声明取 DbType.Date / DbType.Time —— 四家驱动都能直接收 DateOnly / TimeOnly；
            //   Oracle 两个都不收（实测 DateOnly → ArgumentException / InvalidCastException），
            //   由 ParameterBinder 按方言钩子转成 DateTime（date）/ IntervalDS（time）。
            { typeof(DateOnly), DbType.Date },
            { typeof(TimeOnly), DbType.Time },

            // ★ D184：无符号整数。中立声明取 Int64 —— 载体是「装得下 0–4294967295 的有符号大整数」
            //   （bigint / NUMBER(19) / INTEGER）。**不用 DbType.UInt32**：真库实测 SS / PG / Oracle
            //   三家都不支持该 DbType（报「没有映射」/「isn't supported」/ArgumentException）。
            { typeof(uint), DbType.Int64 },

            // 窄整数（P37）：byte / sbyte / ushort 此前**不在白名单**，于是这些属性一标上就在映射期被拒。
            //   三者的全值域都装得进 int（byte 0–255、sbyte -128–127、ushort 0–65535），
            //   载体统一取 Int32 —— 五家都支持，且窄列的隐式收窄由数据库按值判定（超范围才会报错）。
            //   不用 DbType.Byte / UInt16：PG 没有无符号类型，MySQL 的 tinyint 语义还带 signedness 分歧。
            { typeof(byte), DbType.Int32 },
            { typeof(sbyte), DbType.Int32 },
            { typeof(ushort), DbType.Int32 },

            // ulong（P37）：载体 = decimal(20,0)。
            //   不能用 long 装：ulong.MaxValue（18446744073709551615，20 位）超过 long.MaxValue。
            //   DbType.UInt64 在 SS / PG / Oracle 上不被支持（同 D184 对 uint 的结论），
            //   而 decimal 五家都认 —— 唯一能无损承载全值域的公共载体。
            //   ★ 精度由 ParameterCollector 显式声明为 20/0，别依赖驱动默认（默认 18,6 会截断）。
            { typeof(ulong), DbType.Decimal }
        };

        /// <summary>
        /// 判断 CLR 类型是否在白名单内（<see cref="Nullable{T}"/> 先剥皮再判）。
        /// </summary>
        /// <param name="clrType">CLR 类型。</param>
        /// <returns>在白名单内返回 true。</returns>
        public static bool IsSupported(Type clrType)
        {
            // 注意：此处不能写 out _（弃元是 C# 7.0 语法，本项目 LangVersion=6.0）
            DbType ignored;
            return TryResolve(clrType, out ignored);
        }

        /// <summary>
        /// 解析 CLR 类型对应的 <see cref="DbType"/>。不在白名单则返回 false。
        /// </summary>
        /// <param name="clrType">CLR 类型。</param>
        /// <param name="dbType">解析结果。</param>
        /// <returns>解析成功返回 true。</returns>
        public static bool TryResolve(Type clrType, out DbType dbType)
        {
            dbType = DbType.Object;

            if (clrType == null)
            {
                return false;
            }

            Type naked = StripNullable(clrType);

            // enum：按**底层类型**递归（P37 修复 D29 遗留的疑点）。
            //   曾经一律声明成 Int32，于是 `enum : long` 的值超过 21 亿时：
            //   SQL Server 抛 OverflowException（"将参数值从 X 转换到 Int32 失败"）、
            //   PostgreSQL 直接拒绝（NpgsqlDbType 是 Integer、值却是枚举）、
            //   Oracle 更早一步在读回时炸（NUMBER 读回 decimal，Enum.ToObject 不接受）。
            //   而 `enum : long` 的唯一理由就是装得下超过 int 的取值 —— 一律 Int32 等于把它废掉。
            if (naked.IsEnum)
            {
                Type underlying = Enum.GetUnderlyingType(naked);

                // short / int / long 在 Map 里；uint 按 D184 映射成 Int64、ulong 按 P37 映射成 Decimal（统一载体）。
                // ⚠️ **byte / sbyte 不在**列类型白名单（本库不支持 byte 列）⇒ `enum : byte` 落到下面的
                //   兜底 Int32。那不是缺陷：值仍是 byte 装箱、驱动力按 Int32 收，不丢信息 ——
                //   Core 用例 `底层byte的枚举_映射Int32` 把这条事实钉住了。
                return Map.TryGetValue(StripNullable(underlying), out dbType) || FallbackInt32(out dbType);
            }

            return Map.TryGetValue(naked, out dbType);
        }

        /// <summary>兜底：底层类型不在白名单时仍按 Int32（并为调用方留下可注释的理由）。</summary>
        private static bool FallbackInt32(out DbType dbType)
        {
            dbType = DbType.Int32;
            return true;
        }

        /// <summary>
        /// 剥掉 <see cref="Nullable{T}"/> 外壳。
        /// <para>
        /// 文档未列此步骤但属必然：<c>int?</c> 与 <c>int</c> 的参数声明类型相同，
        /// 是否可空由列定义与值本身（DBNull）决定，不由 CLR 外壳决定。
        /// </para>
        /// </summary>
        /// <param name="clrType">CLR 类型。</param>
        /// <returns>剥皮后的类型。</returns>
        public static Type StripNullable(Type clrType)
        {
            if (clrType == null)
            {
                return null;
            }

            Type underlying = Nullable.GetUnderlyingType(clrType);
            return underlying ?? clrType;
        }
    }
}
