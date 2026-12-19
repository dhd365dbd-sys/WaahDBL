using System;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D384：序列族 —— 五引擎真库验证</b>。
    /// <para>
    /// 序列只有三家有（SQL Server / PostgreSQL / Oracle），MySQL 与 SQLite 构建期拒绝。
    /// <b>本文件证明的是「语句真的发到数据库、且真的推进了序列」</b>，
    /// 而黄金文本只能证明「实现符合写用例时的理解」（D382 的逗号缺陷就是这么漏的）。
    /// </para>
    /// <para>
    /// <b>不断言「改步长之后的具体号码」</b>：三家对 <c>ALTER SEQUENCE … INCREMENT BY</c>
    /// 之后下一个值的计算口径不一致（是否把 last_value 按新步长重算），
    /// 那是方言细节、不是本库的契约。契约只有两条：<b>重置后下一个值就是给定值</b>、
    /// <b>连续两次取值之差等于步长</b>。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class SequenceTests
    {
        private const string SeqName = "seq_smoke_order";

        /// <summary>
        /// 建 → 取值（= 起始值）→ 再取（差 = 步长）→ 重置 → 删。
        /// <para>
        /// <b>删除之后必须取不到值</b>（要报错）：这条是本文件唯一能证明
        /// 「语句真发到库上」的断言 —— 若实现退化成「只拼文本不发」，其余断言仍然绿。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 序列_建取改删_三家全流程(DbEngine engine)
        {
            if (engine == DbEngine.MySql || engine == DbEngine.Sqlite)
            {
                using (WaahDBLContext denied = RealDbTargets.CreateContext(engine))
                {
                    DdlSequence deniedSeq = Build(engine);
                    Assert.Equal("DDL.SEQUENCE", Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { denied.Ddl.CreateSequence(deniedSeq); }).Feature);
                }

                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string schema = SchemaFor(engine);
                DropQuietly(db, schema);

                try
                {
                    DdlSequence seq = Build(engine);
                    db.Ddl.CreateSequence(seq);

                    long first = db.Ddl.SequenceNextValue(SeqName, schema);
                    Assert.Equal(5L, first);

                    long second = db.Ddl.SequenceNextValue(SeqName, schema);
                    Assert.Equal(7L, second);

                    DdlSequenceAlter restart = new DdlSequenceAlter();
                    restart.Schema = schema;
                    restart.Name = SeqName;
                    restart.RestartWith = 100;
                    db.Ddl.AlterSequence(restart);

                    long afterRestart = db.Ddl.SequenceNextValue(SeqName, schema);
                    Assert.Equal(100L, afterRestart);

                    DdlSequenceAlter step = new DdlSequenceAlter();
                    step.Schema = schema;
                    step.Name = SeqName;
                    step.IncrementBy = 4;
                    db.Ddl.AlterSequence(step);

                    long afterStep = db.Ddl.SequenceNextValue(SeqName, schema);
                    long nextAfterStep = db.Ddl.SequenceNextValue(SeqName, schema);
                    Assert.Equal(4L, nextAfterStep - afterStep);
                }
                finally
                {
                    db.Ddl.DropSequence(SeqName, schema);
                }

                // 删掉之后必须失败 —— 证明这条链路真的连着库。
                Assert.ThrowsAny<Exception>(
                    delegate { db.Ddl.SequenceNextValue(SeqName, schema); });
            }
        }

        /// <summary>
        /// 同步与异步必须给出<b>同一批号码</b>（AGENTS §1.5：异步是独立代码路径）。
        /// <para>
        /// 判据取「各取三次的序列相等」而不是「值等于 5」：异步用例先跑也没关系，
        /// 只要两条路径推的是同一个序列对象、同一步长。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 序列_同步与异步同形(DbEngine engine)
        {
            if (engine == DbEngine.MySql || engine == DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string schema = SchemaFor(engine);

                long[] sync = new long[3];
                DropQuietly(db, schema);
                try
                {
                    db.Ddl.CreateSequence(Build(engine));
                    for (int i = 0; i < sync.Length; i++)
                    {
                        sync[i] = db.Ddl.SequenceNextValue(SeqName, schema);
                    }
                }
                finally
                {
                    db.Ddl.DropSequence(SeqName, schema);
                }

                long[] asyncValues = new long[3];
                DropQuietly(db, schema);
                try
                {
                    await db.Ddl.CreateSequenceAsync(Build(engine)).ConfigureAwait(false);
                    for (int i = 0; i < asyncValues.Length; i++)
                    {
                        asyncValues[i] = await db.Ddl.SequenceNextValueAsync(SeqName, schema)
                            .ConfigureAwait(false);
                    }

                    // 异步侧的改序列也走一遍（同步/异步对称的另一半）。
                    DdlSequenceAlter restart = new DdlSequenceAlter();
                    restart.Schema = schema;
                    restart.Name = SeqName;
                    restart.RestartWith = 500;
                    await db.Ddl.AlterSequenceAsync(restart).ConfigureAwait(false);
                }
                finally
                {
                    await db.Ddl.DropSequenceAsync(SeqName, schema).ConfigureAwait(false);
                }

                Assert.Equal(sync[0], asyncValues[0]);
                Assert.Equal(sync[1], asyncValues[1]);
                Assert.Equal(sync[2], asyncValues[2]);
                Assert.Equal(5L, asyncValues[0]);
                Assert.Equal(7L, asyncValues[1]);
                Assert.Equal(9L, asyncValues[2]);
            }
        }

        private static DdlSequence Build(DbEngine engine)
        {
            DdlSequence seq = new DdlSequence();
            seq.Schema = SchemaFor(engine);
            seq.Name = SeqName;
            seq.StartWith = 5;
            seq.IncrementBy = 2;
            seq.Cache = 2;
            return seq;
        }

        /// <summary>
        /// Oracle <b>不给 schema</b>：它的 schema 就是用户名（大写），
        /// 而测试用的 <c>RealDbTargets.TestSchema</c> 是小写、且表名一律带引用符 ——
        /// 拼成 <c>"waahdbltest"."seq"</c> 会报 ORA-00942（该 schema 不存在）。
        /// 其余方言都用测试 schema。
        /// </summary>
        private static string SchemaFor(DbEngine engine)
        {
            return engine == DbEngine.Oracle ? null : RealDbTargets.TestSchema;
        }

        private static void DropQuietly(WaahDBLContext db, string schema)
        {
            try
            {
                db.Ddl.DropSequence(SeqName, schema);
            }
            catch (Exception)
            {
                // 上一轮残留 / 本来就不存在 —— 都要继续跑。
            }
        }
    }
}
