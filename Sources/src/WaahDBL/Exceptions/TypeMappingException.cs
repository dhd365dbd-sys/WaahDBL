using System;

namespace WaahDBL
{
    /// <summary>
    /// 原生 SQL 结果集反射映射失败时抛出（主计划 §5.6.2）。
    /// <para>
    /// 触发条件：SQL 返回的某列在目标类型上找不到同名（忽略大小写）的可写属性。
    /// 异常消息里列出未映射的列名，便于诊断（"SELECT 了 5 列，实体只有 3 个属性"这类错位）。
    /// </para>
    /// </summary>
    public sealed class TypeMappingException : Exception
    {
        /// <summary>目标 CLR 类型。</summary>
        public Type TargetType { get; private set; }

        /// <summary>未映射的列名清单。</summary>
        public string[] UnmappedColumns { get; private set; }

        /// <summary>
        /// 构造异常。
        /// </summary>
        /// <param name="message">说明。</param>
        /// <param name="targetType">目标类型。</param>
        /// <param name="unmappedColumns">未映射列。</param>
        public TypeMappingException(string message, Type targetType, string[] unmappedColumns)
            : base(message)
        {
            TargetType = targetType;
            UnmappedColumns = unmappedColumns;
        }
    }
}
