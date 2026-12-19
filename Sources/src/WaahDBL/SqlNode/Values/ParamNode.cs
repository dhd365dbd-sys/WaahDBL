using System;
using System.Data;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 参数占位节点。编译期由 ParameterCollector 生成，渲染期由 IDialect 决定前缀。
    /// <para>
    /// 参数化是硬性的：常量一律走此节点，不允许被内联进 SQL 文本
    /// （内联 = SQL 注入面 + 计划缓存失效 + Golden 测试不稳定）。
    /// </para>
    /// </summary>
    public sealed class ParamNode : SqlNodeBase
    {
        /// <summary>逻辑参数名（不含前缀，如 "p0"）。前缀由 IDialect.ParameterPrefix 决定。</summary>
        public string Name { get; private set; }

        /// <summary>
        /// 参数值。闭包变量在编译期就已求值，这里放的是最终值。
        /// <para>
        /// setter 是 <c>internal</c> 的：只有值审计（<c>db.Aop.AuditValue</c>）会在<b>渲染前</b>
        /// 改写它 —— 渲染器读的是「访问到该节点那一刻的 <see cref="Value"/>」，所以改在这里
        /// 就等于改了真正发出去的参数。对使用者仍是只读的（外部无法改，AST 的不可变契约不受影响）。
        /// </para>
        /// </summary>
        public object Value { get; internal set; }

        /// <summary>参数声明类型。null = 交由执行层按值类型推导。</summary>
        public DbType? DbType { get; private set; }

        /// <summary>
        /// <b>声明时的 CLR 类型</b>（D183）：<c>Sql.Param&lt;T&gt;</c> 的泛型实参，或列的 CLR 类型。
        /// null = 未声明（执行层按运行时值推断）。
        /// </summary>
        public Type ClrType { get; private set; }

        /// <summary>字符串参数长度（来自 [Column(Length=…)]）。null = 不限。</summary>
        public int? Size { get; private set; }

        /// <summary>decimal 精度（来自 [Column(Precision=…)]）。null = 不限。</summary>
        public byte? Precision { get; private set; }

        /// <summary>
        /// decimal 小数位（来自 [Column(Scale=…)]）。
        /// 不给 Scale 时部分 ADO.NET 版本按 0 截断，0.125 会静默存成 0.13（V15 §2.4.1 坑 2）。
        /// </summary>
        public byte? Scale { get; private set; }

        /// <summary>
        /// 构造一个不带显式类型声明的参数节点。
        /// </summary>
        /// <param name="name">逻辑参数名（不含前缀）。</param>
        /// <param name="value">参数值。</param>
        public ParamNode(string name, object value)
            : this(name, value, null, null, null, null)
        {
        }

        /// <summary>
        /// 构造一个带完整类型声明的参数节点（白名单推导或 [Column] 逃生舱的产物）。
        /// </summary>
        /// <param name="name">逻辑参数名（不含前缀）。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">参数声明类型。</param>
        /// <param name="size">字符串长度。</param>
        /// <param name="precision">decimal 精度。</param>
        /// <param name="scale">decimal 小数位。</param>
        public ParamNode(string name, object value, DbType? dbType, int? size, byte? precision, byte? scale)
            : this(name, value, dbType, size, precision, scale, null)
        {
        }

        /// <summary>
        /// 构造一个带完整类型声明 + <b>声明 CLR 类型</b>的参数节点（D183）。
        /// <para>
        /// <see cref="ClrType"/> 只用于<b>空值</b>时判形态（<c>TimeSpan</c> 在 PG/Oracle 上不是
        /// <c>bigint</c>），以及让 <c>Sql.Param&lt;T&gt;</c> 能精确表达「可空 / 自定义类型」。
        /// </para>
        /// </summary>
        /// <param name="name">逻辑参数名（不含前缀）。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">参数声明类型。</param>
        /// <param name="size">字符串长度。</param>
        /// <param name="precision">decimal 精度。</param>
        /// <param name="scale">decimal 小数位。</param>
        /// <param name="clrType">声明时的 CLR 类型（可为 null）。</param>
        public ParamNode(
            string name, object value, DbType? dbType, int? size, byte? precision, byte? scale, Type clrType)
        {
            Name = name;
            Value = value;
            DbType = dbType;
            Size = size;
            Precision = precision;
            Scale = scale;
            ClrType = clrType;
        }
    }
}
