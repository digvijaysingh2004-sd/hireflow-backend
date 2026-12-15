namespace HireFlow.Hiring.Domain;

public static class ApplicationStatuses
{
    // Order of the hiring pipeline. Applications only move forward, but can skip stages.
    private static readonly string[] Pipeline =
        ["Submitted", "UnderReview", "Shortlisted", "InterviewScheduled", "Offered", "Hired"];

    public static bool IsFinal(string status) => status is "Hired" or "Rejected" or "Withdrawn";

    /// <summary>
    /// Whether hiring staff can move an application between two statuses. Only candidates can withdraw.
    /// </summary>
    public static bool CanStaffMove(string from, string to)
    {
        if (IsFinal(from)) return false;

        return to switch
        {
            "Rejected" => true,
            "Hired" => from == "Offered",
            _ => Array.IndexOf(Pipeline, to) > Array.IndexOf(Pipeline, from)
        };
    }
}
