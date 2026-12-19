using System;
using System.Data.Common;
using System.Xml;
using WaahDBL.Dialect;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>XML 读器的 OUT 回写装饰器</b>（D140）：把 <see cref="DbCommand"/> 的输出参数
    /// 延迟到读器<b>关闭时</b>才拷回 <see cref="ParameterSpec"/>。
    /// <para>
    /// <b>为什么必须包一层</b>：<c>SqlCommand.ExecuteXmlReader</c> 返回的是 <see cref="XmlReader"/>，
    /// 它不是 <see cref="DbDataReader"/>，套不上 <see cref="OutputParameterReader"/>。
    /// 而输出参数同样要等<b>结果集被消费完</b>才由服务端回填 —— 提前读只会拿到 <c>DBNull</c>
    /// （比「读到 null」更糟的是它看起来像「参数本来就是空」）。
    /// </para>
    /// <para>
    /// <b>为什么不缓冲成字符串再返回</b>：那样确实简单，但会改变内存画像 ——
    /// <c>FOR XML</c> 的结果可能有几十兆，本类存在的意义就是别把流式读变成一次性加载。
    /// 所以这里做的是<b>纯转发 + 两处拦截</b>（<see cref="Close"/> / <see cref="Dispose(bool)"/>），
    /// 其余成员一律原样委托。
    /// </para>
    /// </summary>
    internal sealed class OutputParameterXmlReader : XmlReader
    {
        private readonly XmlReader _inner;
        private readonly DbCommand _command;
        private readonly ParameterSpec[] _parameters;
        private bool _writtenBack;

        /// <summary>
        /// 读器作用域（D258）—— ★ <b>B40 / D317</b>：XML 读器此前<b>完全没登记</b>这一位，
        /// 于是 <c>EnsureNoOpenReader</c> 对 XML 路径全线失效 ——
        /// <c>using (xmlReader)</c> 里开事务不会被拦，而真驱动在同一连接上「读器未关就开事务」
        /// 会抛一个和成因毫无关系的错。
        /// </summary>
        private readonly IDisposable _scope;

        internal OutputParameterXmlReader(
            XmlReader inner, DbCommand command, ParameterSpec[] parameters, IDisposable scope)
        {
            _inner = inner;
            _command = command;
            _parameters = parameters;
            _scope = scope;
        }

        /// <summary>把输出参数拷回规格（幂等：<c>Close</c> 后又 <c>Dispose</c> 不会重复拷）。</summary>
        private void WriteBackOnce()
        {
            if (_writtenBack)
            {
                return;
            }

            _writtenBack = true;

            try
            {
                OutputParameterReader.WriteBack(_parameters, _command);
            }
            finally
            {
                // 读器已收尾 ⇒ 先摘作用域，再释放命令
                // （命令由本装饰器持有：ExecuteXmlReader 不返回命令给调用方）。
                if (_scope != null)
                {
                    _scope.Dispose();
                }

                _command.Dispose();
            }
        }

        // ─────────────── 拦截点 ───────────────

        public override void Close()
        {
            try
            {
                _inner.Close();
            }
            finally
            {
                WriteBackOnce();
                base.Close();
            }
        }

        protected override void Dispose(bool disposing)
        {
            try
            {
                if (disposing)
                {
                    _inner.Dispose();
                }
            }
            finally
            {
                if (disposing)
                {
                    WriteBackOnce();
                }

                base.Dispose(disposing);
            }
        }

        // ─────────────── 纯转发（抽象成员） ───────────────

        public override XmlNodeType NodeType
        {
            get { return _inner.NodeType; }
        }

        public override string LocalName
        {
            get { return _inner.LocalName; }
        }

        public override string NamespaceURI
        {
            get { return _inner.NamespaceURI; }
        }

        public override string Prefix
        {
            get { return _inner.Prefix; }
        }

        public override string Value
        {
            get { return _inner.Value; }
        }

        public override int Depth
        {
            get { return _inner.Depth; }
        }

        public override string BaseURI
        {
            get { return _inner.BaseURI; }
        }

        public override bool IsEmptyElement
        {
            get { return _inner.IsEmptyElement; }
        }

        public override int AttributeCount
        {
            get { return _inner.AttributeCount; }
        }

        public override bool EOF
        {
            get { return _inner.EOF; }
        }

        public override ReadState ReadState
        {
            get { return _inner.ReadState; }
        }

        public override XmlNameTable NameTable
        {
            get { return _inner.NameTable; }
        }

        public override bool Read()
        {
            return _inner.Read();
        }

        public override bool ReadAttributeValue()
        {
            return _inner.ReadAttributeValue();
        }

        public override void ResolveEntity()
        {
            _inner.ResolveEntity();
        }

        public override void MoveToAttribute(int i)
        {
            _inner.MoveToAttribute(i);
        }

        public override bool MoveToAttribute(string name)
        {
            return _inner.MoveToAttribute(name);
        }

        public override bool MoveToAttribute(string name, string ns)
        {
            return _inner.MoveToAttribute(name, ns);
        }

        public override bool MoveToFirstAttribute()
        {
            return _inner.MoveToFirstAttribute();
        }

        public override bool MoveToNextAttribute()
        {
            return _inner.MoveToNextAttribute();
        }

        public override bool MoveToElement()
        {
            return _inner.MoveToElement();
        }

        public override string GetAttribute(int i)
        {
            return _inner.GetAttribute(i);
        }

        public override string GetAttribute(string name)
        {
            return _inner.GetAttribute(name);
        }

        public override string GetAttribute(string name, string ns)
        {
            return _inner.GetAttribute(name, ns);
        }

        public override string LookupNamespace(string prefix)
        {
            return _inner.LookupNamespace(prefix);
        }

        // ─────────────── 纯转发（虚成员，转发以保持读写特性） ───────────────

        public override XmlReaderSettings Settings
        {
            get { return _inner.Settings; }
        }

        public override bool HasValue
        {
            get { return _inner.HasValue; }
        }

        public override bool CanResolveEntity
        {
            get { return _inner.CanResolveEntity; }
        }

        public override bool IsDefault
        {
            get { return _inner.IsDefault; }
        }

        public override string XmlLang
        {
            get { return _inner.XmlLang; }
        }

        public override XmlSpace XmlSpace
        {
            get { return _inner.XmlSpace; }
        }

        public override bool CanReadValueChunk
        {
            get { return _inner.CanReadValueChunk; }
        }

        public override int ReadValueChunk(char[] buffer, int index, int count)
        {
            return _inner.ReadValueChunk(buffer, index, count);
        }

        public override string this[int i]
        {
            get { return _inner[i]; }
        }

        public override string this[string name]
        {
            get { return _inner[name]; }
        }

        public override string this[string name, string ns]
        {
            get { return _inner[name, ns]; }
        }
    }
}
