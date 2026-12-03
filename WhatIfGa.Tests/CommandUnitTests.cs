using System.Windows.Input;
using WhatIfGa.Commands;

namespace WhatIfGa.Tests;

internal static class CommandUnitTests
{
    [UnitTest]
    public static void RelayCommandExecutesWithAnyParameter()
    {
        var calls = 0;
        ICommand command = new RelayCommand(() => calls++);
        TestAssert.True(command.CanExecute(null));
        command.Execute(new object());
        TestAssert.Equal(1, calls);
    }

    [UnitTest]
    public static void RelayCommandReevaluatesItsPredicate()
    {
        var allowed = false;
        var calls = 0;
        var command = new RelayCommand(() => calls++, () => allowed);
        TestAssert.False(command.CanExecute(null));
        command.Execute(null);
        TestAssert.Equal(0, calls);
        allowed = true;
        TestAssert.True(command.CanExecute(null));
        command.Execute(null);
        TestAssert.Equal(1, calls);
    }

    [UnitTest]
    public static void RelayCommandPublishesCanExecuteChanges()
    {
        var command = new RelayCommand(() => { });
        object? sender = null;
        EventArgs? arguments = null;
        command.CanExecuteChanged += (source, args) => { sender = source; arguments = args; };
        command.NotifyCanExecuteChanged();
        TestAssert.True(ReferenceEquals(command, sender));
        TestAssert.True(ReferenceEquals(EventArgs.Empty, arguments));
    }

    [UnitTest]
    public static void RelayCommandPropagatesOperationErrors()
    {
        var error = new InvalidOperationException("operation failed");
        var command = new RelayCommand(() => throw error);
        TestAssert.Throws<InvalidOperationException>(() => command.Execute(null));
        TestAssert.True(command.CanExecute(null));
    }

    [UnitTest]
    public static async Task AsyncCommandExecutesAndBecomesAvailableAgain()
    {
        var calls = 0;
        var command = new AsyncCommand(() => { calls++; return Task.CompletedTask; });
        await command.ExecuteAsync();
        await command.ExecuteAsync();
        TestAssert.Equal(2, calls);
        TestAssert.True(command.CanExecute(null));
    }

    [UnitTest]
    public static async Task AsyncCommandHonorsItsPredicate()
    {
        var allowed = false;
        var calls = 0;
        var command = new AsyncCommand(() => { calls++; return Task.CompletedTask; }, () => allowed);
        await command.ExecuteAsync();
        TestAssert.Equal(0, calls);
        allowed = true;
        await command.ExecuteAsync();
        TestAssert.Equal(1, calls);
    }

    [UnitTest]
    public static async Task AsyncCommandRejectsReentryWhileOperationIsPending()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var command = new AsyncCommand(async () => { calls++; await completion.Task; });
        var running = command.ExecuteAsync();
        try
        {
            TestAssert.False(command.CanExecute(null));
            await command.ExecuteAsync();
            TestAssert.Equal(1, calls);
        }
        finally
        {
            completion.TrySetResult();
            await running;
        }
        TestAssert.True(command.CanExecute(null));
    }

    [UnitTest]
    public static async Task AsyncCommandPublishesBusyAndIdleTransitions()
    {
        var command = new AsyncCommand(() => Task.CompletedTask);
        var states = new List<bool>();
        var senders = new List<object?>();
        command.CanExecuteChanged += (sender, _) => { senders.Add(sender); states.Add(command.CanExecute(null)); };
        await command.ExecuteAsync();
        TestAssert.SequenceEqual(new[] { false, true }, states);
        TestAssert.True(senders.All(sender => ReferenceEquals(command, sender)));
    }

    [UnitTest]
    public static async Task AsyncCommandRestoresAvailabilityAfterFailure()
    {
        var command = new AsyncCommand(() => Task.FromException(new InvalidOperationException("failed")));
        await TestAssert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteAsync());
        TestAssert.True(command.CanExecute(null));
    }

    [UnitTest]
    public static async Task AsyncCommandRestoresAvailabilityAfterCancellation()
    {
        var command = new AsyncCommand(() => Task.FromCanceled(new CancellationToken(true)));
        await TestAssert.ThrowsAsync<OperationCanceledException>(() => command.ExecuteAsync());
        TestAssert.True(command.CanExecute(null));
    }

    [UnitTest]
    public static void AsyncCommandCanPublishExplicitCanExecuteChanges()
    {
        var command = new AsyncCommand(() => Task.CompletedTask);
        var calls = 0;
        command.CanExecuteChanged += (_, _) => calls++;
        command.NotifyCanExecuteChanged();
        TestAssert.Equal(1, calls);
    }

    [UnitTest]
    public static void AsyncCommandICommandEntryPointStartsOperation()
    {
        var calls = 0;
        ICommand command = new AsyncCommand(() => { calls++; return Task.CompletedTask; });
        command.Execute("ignored parameter");
        TestAssert.Equal(1, calls);
    }
}
