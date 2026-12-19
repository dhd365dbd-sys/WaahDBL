using System;

namespace WaahDBL
{
    /// <summary>
    /// <b>命名的数据库连接</b>（D288）—— 多工厂 / 多副本场景下给每条连接串一个可引用的名字。
    /// <para>
    /// 名字用于：<c>db.ForFactory("A")</c>、<c>db.UseSlaver("A从2")</c>、AOP 的 <c>TargetName</c>、
    /// 以及诊断输出。它<b>不参与 SQL 生成</b>，只用于选择连接。
    /// </para>
    /// </summary>
    public sealed class NamedConnection
    {
        /// <summary>创建一个命名连接。</summary>
        /// <param name="name">名字（不可为空，供 <c>ForFactory</c> / <c>UseSlaver</c> 引用）。</param>
        /// <param name="connectionString">连接串。</param>
        public NamedConnection(string name, string connectionString)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("连接名不能为空。", "name");
            }

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new ArgumentException("连接串不能为空（名字：" + name + "）。", "connectionString");
            }

            Name = name;
            ConnectionString = connectionString;
        }

        /// <summary>名字（"A主1" / "A从2" / "factory-a"）。</summary>
        public string Name { get; private set; }

        /// <summary>连接串。</summary>
        public string ConnectionString { get; private set; }
    }
}
