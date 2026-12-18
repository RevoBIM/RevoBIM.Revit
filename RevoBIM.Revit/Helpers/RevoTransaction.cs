using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace RevoBIM.Helpers
{
    /// <summary>
    /// Deletes every warning so Revit does not stop a run to show it. Errors are left alone: Revit still rolls the
    /// transaction back at commit if one is not resolved. Pass a <paramref name="log"/> to hear what was deleted.
    /// </summary>
    public sealed class RevoWarningsDeleted : IFailuresPreprocessor
    {
        private readonly Action<string> log;

        /// <summary>How many warnings this preprocessor has deleted since it was made.</summary>
        public int Deleted { get; private set; }

        public RevoWarningsDeleted(Action<string> log = null) { this.log = log; }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            IList<FailureMessageAccessor> messages;
            try { messages = accessor.GetFailureMessages(); }
            catch (Exception) { return FailureProcessingResult.Continue; }
            foreach (FailureMessageAccessor message in messages)
            {
                try
                {
                    if (message.GetSeverity() != FailureSeverity.Warning) continue;
                    if (log != null)
                    {
                        string text = "";
                        try { text = message.GetDescriptionText(); } catch (Exception) { }
                        log("warning deleted: " + text);
                    }
                    accessor.DeleteWarning(message);
                    Deleted++;
                }
                catch (Exception)
                {
                }
            }
            return FailureProcessingResult.Continue;
        }
    }

    /// <summary>
    /// The one way new code should open a transaction: started, warnings handled by a preprocessor, cleared after a
    /// rollback, and never left open if something goes wrong before the caller gets it back. Use it with <c>using</c>.
    /// Tools that already have their own transaction helper keep it; use this one in new tools and when touching one.
    /// </summary>
    public static class RevoTransaction
    {
        /// <summary>
        /// Starts a transaction named <paramref name="name"/>. <paramref name="preprocessor"/> handles its failures
        /// (default: <see cref="RevoWarningsDeleted"/>). If starting it or setting its options throws, it is rolled back
        /// and disposed before the exception goes on, so Revit is not left with a transaction open.
        /// </summary>
        public static Transaction Start(Document doc, string name, IFailuresPreprocessor preprocessor = null)
        {
            var transaction = new Transaction(doc, name);
            try
            {
                transaction.Start();
                FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(preprocessor ?? new RevoWarningsDeleted());
                options.SetClearAfterRollback(true);
                transaction.SetFailureHandlingOptions(options);
                return transaction;
            }
            catch (Exception)
            {
                End(transaction);
                throw;
            }
        }

        /// <summary>
        /// Runs <paramref name="body"/> in one transaction and commits it; if the body throws, the transaction is rolled
        /// back and the exception goes on. Returns the commit status (Committed, or RolledBack when Revit refused it).
        /// </summary>
        public static TransactionStatus Run(Document doc, string name, Action body, IFailuresPreprocessor preprocessor = null)
        {
            using (Transaction transaction = Start(doc, name, preprocessor))
            {
                try
                {
                    body();
                    return transaction.Commit();
                }
                catch (Exception)
                {
                    RollBack(transaction);
                    throw;
                }
            }
        }

        private static void RollBack(Transaction transaction)
        {
            try
            {
                if (transaction.IsValidObject && transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Rolls back a transaction that is still open and disposes it, ignoring anything that fails on the way.</summary>
        public static void End(Transaction transaction)
        {
            if (transaction == null) return;
            RollBack(transaction);
            try { transaction.Dispose(); } catch (Exception) { }
        }
    }
}
