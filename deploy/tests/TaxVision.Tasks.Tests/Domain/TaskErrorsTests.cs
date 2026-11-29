using TaxVision.Tasks.Domain.Tasks;

namespace TaxVision.Tasks.Tests.Domain;

// i18n: el mensaje no cambia y los números viajan en `params` para el plural del front.
public sealed class TaskErrorsTests
{
    [Fact]
    public void TooManyChildren_sends_the_maximum()
    {
        var error = TaskErrors.TooManyChildren(20);

        Assert.Equal("A task cannot have more than 20 direct subtasks.", error.Message);
        Assert.Equal(20, error.Params?["max"]);
    }

    [Fact]
    public void BlockedByDependencies_sends_the_count()
    {
        var error = TaskErrors.BlockedByDependencies(3);

        Assert.Equal("The task is blocked by 3 unfinished dependency(ies).", error.Message);
        Assert.Equal(3, error.Params?["count"]);
    }

    [Fact]
    public void HasOpenSubtasks_sends_the_count()
    {
        var error = TaskErrors.HasOpenSubtasks(2);

        Assert.Equal("The task still has 2 open subtask(s).", error.Message);
        Assert.Equal(2, error.Params?["count"]);
    }

    [Theory]
    [InlineData(1, "1 open task uses this status. Choose where to move it.")]
    [InlineData(4, "4 open tasks use this status. Choose where to move them.")]
    public void Status_InUse_sends_the_count(int openTasks, string message)
    {
        var error = TaskErrors.Status.InUse(openTasks);

        Assert.Equal(message, error.Message);
        Assert.Equal(openTasks, error.Params?["count"]);
    }

    [Fact]
    public void Dependency_GraphTooLarge_sends_the_node_limit()
    {
        var error = TaskErrors.Dependency.GraphTooLarge;

        Assert.Equal("The dependency graph exceeds the 500-node traversal limit.", error.Message);
        Assert.Equal(500, error.Params?["maxNodes"]);
    }
}
