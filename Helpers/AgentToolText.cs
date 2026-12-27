using System.Text.Json.Nodes;
using Curia.Models;

namespace Curia.Helpers;

/// <summary>Agent Chat の道具の名前と引数を、画面に出す英語の文にする。知らない道具は名前をそのまま出す。</summary>
public static class AgentToolText
{
    /// <summary>道具の1行に出す文。</summary>
    public static string Row(AgentToolCall? call) => call?.Tool switch
    {
        null => "Tool",
        "get_schedule" => "Read the schedule",
        "get_tasks" => "Read tasks",
        "get_today_tasks" => "Read today’s tasks",
        "get_project_tasks" => "Read project tasks",
        "get_team_tasks" => "Read team tasks",
        "get_open_issues" => "Read open issues",
        "get_project_context" => "Read project context",
        "get_state_snapshot" => "Read the current state",
        "list_projects" => "List projects",
        "read_current_focus" => "Read the current focus",
        "read_project_summary" => "Read the project summary",
        "read_managed_file" => "Read a file",
        "search_decision_logs" => "Search decision logs",
        "search_knowledge" => "Search knowledge",
        "search_wiki" => "Search the wiki",
        "ask_knowledge_base" => "Ask the wiki",
        "navigate_to_page" => "Open a page",
        "open_in_editor" => "Open in Editor",
        "complete_task" => "Complete a task",
        "change_task_due" => "Change a due date",
        "create_task" => "Create a task",
        "undo_task_completion" => "Undo a completion",
        "capture_inbox_note" or "capture_note" => "Add a note to the capture log",
        "sync_asana" => "Run Asana sync",
        "update_current_focus" => "Draft a focus update",
        "create_decision_log" or "append_decision_log" => "Draft a decision log",
        "append_to_file" => "Add text to a file",
        _ => call.Tool,
    };

    /// <summary>承認の札の題名。何に何をするかを尋ねる。</summary>
    public static string ApprovalTitle(AgentToolCall? call) => call?.Tool switch
    {
        null => "Approve this action?",
        "complete_task" => "Complete this task?",
        "change_task_due" => Arg(call, "clear").Equals("true", StringComparison.OrdinalIgnoreCase)
            ? "Clear the due date of this task?"
            : First(Arg(call, "due_at"), Arg(call, "due_on")) is { Length: > 0 } due
                ? $"Change the due date of this task to {due}?"
                : "Change the due date of this task?",
        "create_task" => Arg(call, "source").Equals("asana", StringComparison.OrdinalIgnoreCase)
            ? "Create this task in Asana?"
            : "Create this local task?",
        "undo_task_completion" => "Undo this task completion?",
        "capture_inbox_note" or "capture_note" => "Add this note to the capture log?",
        "sync_asana" => "Run Asana sync?",
        "update_current_focus" => "Draft a focus update?",
        "create_decision_log" or "append_decision_log" => "Draft a decision log?",
        "append_to_file" => "Add text to this file?",
        _ => $"Run {call.Tool}?",
    };

    /// <summary>承認の札の対象。タスクの題名は番号しか渡ってこないので、呼び出し側が分かれば渡す。</summary>
    public static string ApprovalTarget(AgentToolCall? call, string? taskTitle)
    {
        if (call == null) return "";
        var what = call.Tool switch
        {
            "complete_task" or "change_task_due" => First(taskTitle ?? "", $"Task {Arg(call, "task_id")}"),
            "create_task" => Arg(call, "title"),
            "capture_inbox_note" or "capture_note" => Arg(call, "content"),
            "create_decision_log" or "append_decision_log" => Arg(call, "decision"),
            "append_to_file" => Arg(call, "path"),
            _ => "",
        };
        return string.Join(" · ", new[] { what, Arg(call, "project"), Arg(call, "workstream") }.Where(s => s.Length > 0));
    }

    private static string Arg(AgentToolCall call, string name) => call.Arguments[name] switch
    {
        null => "",
        JsonValue value => value.ToString().Trim(),
        var other => other.ToJsonString(),
    };

    private static string First(string a, string b) => a.Length > 0 ? a : b;
}
