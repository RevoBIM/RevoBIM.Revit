using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace RevoBIM.Helpers
{
    /// <summary>
    /// Clears warnings; collects errors and rolls back, so the caller can say why. For <see cref="RevoTransaction"/>.
    /// Shared by Ray Cast (where it began) and Legend Scaler.
    /// </summary>
    internal sealed class RevoFailures : IFailuresPreprocessor
    {
        public readonly List<string> Errors = new List<string>();
        public int Warnings;

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            bool error = false;
            foreach (FailureMessageAccessor m in accessor.GetFailureMessages())
            {
                if (m.GetSeverity() == FailureSeverity.Warning)
                {
                    accessor.DeleteWarning(m);
                    Warnings++;
                }
                else
                {
                    error = true;
                    try
                    {
                        Errors.Add(m.GetDescriptionText());
                    }
                    catch (Exception)
                    {
                        Errors.Add("an error");
                    }
                }
            }
            return error ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
        }
    }
}
