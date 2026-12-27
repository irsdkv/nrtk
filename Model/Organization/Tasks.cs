namespace Nrtk;

public enum TaskOperation { Assign, Amend, Cancel, Complete }

public sealed record TaskOrder(string Recipient, string Id, string Text = "",
    TaskOperation Operation = TaskOperation.Assign, Point? Destination = null);

public sealed partial record ActorAction { public TaskOrder? Task { get; init; } }
public sealed partial record MessageContent { public TaskOrder? Task { get; init; } }

public sealed partial class Knowledge
{
    internal string? ApplyTask(string sender, TaskOrder order, long nowUs, bool amendOthers)
    {
        var previous = brief.Tasks.FirstOrDefault(t => t.Id == order.Id);
        if (order.Operation == TaskOperation.Assign)
        {
            if (previous != null) return "Номер задачи уже занят";
            var added = new KnownTask(order.Id, order.Text, order.Destination, sender, sender, 1, nowUs, TaskState.Active);
            brief = brief with { Tasks = brief.Tasks.Add(added) };
            return null;
        }

        if (previous?.State != TaskState.Active) return "Нет действующей задачи с таким номером";
        if (order.Operation != TaskOperation.Complete && previous.Author != sender && !amendOthers)
            return "Нет права менять чужую задачу";
        var revised = previous with { UpdatedBy = sender, ChangedUs = nowUs, Revision = checked(previous.Revision + 1) };
        revised = order.Operation switch
        {
            TaskOperation.Amend => revised with { Text = order.Text, Destination = order.Destination },
            TaskOperation.Cancel => revised with { State = TaskState.Cancelled },
            TaskOperation.Complete => revised with { State = TaskState.Completed },
            _ => throw new ArgumentException("Неизвестная операция с задачей.")
        };
        brief = brief with { Tasks = brief.Tasks.Replace(previous, revised) };
        if (revised.State != TaskState.Active && brief.Directive?.TaskId == revised.Id)
            brief = brief with { Directive = null, DirectiveRevision = checked(brief.DirectiveRevision + 1) };
        return null;
    }
}

public sealed partial class Episode
{
    private string? SendTask(string actor, TaskOrder order)
    {
        if (string.IsNullOrWhiteSpace(order.Id) || !Enum.IsDefined(order.Operation) ||
            order.Operation is TaskOperation.Assign or TaskOperation.Amend &&
            !Organization.ValidTask(order.Id, order.Text, order.Destination))
            return "Проверьте номер и содержание задачи";
        if (order.Operation == TaskOperation.Complete)
            return order.Recipient == actor
                ? ApplyTask(actor, order)
                : "Завершить можно только свою задачу";
        if (!delivery.Addresses(actor).Any(a => a.Address == order.Recipient && a.CanSend && !a.Group))
            return "Для поручения нужен доступный личный адрес";

        var mail = Scenario.Mail;
        return delivery.Send(actor, order.Recipient, new() { Task = order }, mail.MessageBytes,
            mail.LifetimeUs, confirm: true) == null ? "Поручение не отправлено" : null;
    }

    private DeliveryResult ReceiveTask(Message message, string recipient)
    {
        var order = message.Body.Task!;
        if (order.Recipient != recipient || order.Operation == TaskOperation.Complete)
            throw new InvalidDataException("Проверьте получателя и тип переданного поручения.");
        journal.Add(NowUs, "task-received", message.Sender,
            $"Получен запрос №{Message.Number(message.Id)} · задача «{order.Id}» → {recipient}",
            message.Id, recipient, task: order);
        ApplyTask(message.Sender, order, message.Id);
        return new();
    }

    private string? ApplyTask(string sender, TaskOrder order, long? messageId = null)
    {
        // Delivery and acceptance are separate. A receipt never grants access to a machine.
        bool Can(PermissionKind kind) => Allowed(new(sender, kind, order.Recipient));
        var reason = order.Operation != TaskOperation.Complete && !Can(PermissionKind.AssignTask)
            ? "Нет права ставить задачи"
            : KnowledgeOf(order.Recipient).ApplyTask(sender, order, NowUs, Can(PermissionKind.AmendOthers));
        if (reason == null && order.Operation != TaskOperation.Amend)
            staff.Assigned(order.Recipient, order.Operation == TaskOperation.Assign ? 1 : -1);
        string operation = order.Operation switch
        {
            TaskOperation.Assign => "Постановка",
            TaskOperation.Amend => "Изменение",
            TaskOperation.Cancel => "Отмена",
            _ => "Завершение"
        };
        journal.Add(NowUs, "task", sender,
            $"{operation} задачи «{order.Id}» · {order.Recipient} · {reason ?? "принято"}", messageId, order.Recipient);
        return reason;
    }
}
