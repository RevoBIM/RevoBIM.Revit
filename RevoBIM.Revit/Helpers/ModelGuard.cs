using System;
using Autodesk.Revit.DB;

namespace RevoBIM.Helpers
{
    /// <summary>Two checks for tools whose window stays open: the model is still the one that was read, and a commit really landed.</summary>
    internal static class ModelGuard
    {
        /// <summary>Whether the model a list was read from is still open and is this one. Element ids mean nothing in another model.</summary>
        public static bool IsSame(Document readFrom, Document now)
        {
            return readFrom != null && now != null && readFrom.IsValidObject && now.IsValidObject && readFrom.Equals(now);
        }

        /// <summary>Stops a write whose rows were read from another model.</summary>
        public static void RequireSame(Document readFrom, Document now)
        {
            if (!IsSame(readFrom, now))
                throw new InvalidOperationException("this list was read from another model. Go back to that model, or refresh the list here, then try again.");
        }

        /// <summary>
        /// Commits, and throws when Revit rolled the change back instead: Commit says so only in what it returns.
        /// (Pending is not a failure: Revit is still waiting for an answer to a warning.)
        /// </summary>
        public static void CommitOrThrow(this Transaction transaction)
        {
            TransactionStatus status = transaction.Commit();
            if (status == TransactionStatus.RolledBack || status == TransactionStatus.Error)
                throw new InvalidOperationException("Revit rolled the change back, so nothing was written.");
        }
    }
}
