namespace Homebase.Tests;

/// <summary>
/// A test class with something to put away after each test, such as a temporary folder or a mail server.
/// xunit 2 never calls DisposeAsync on a class that's only <see cref="IAsyncDisposable"/>, and says nothing about it;
/// <see cref="IAsyncLifetime"/> is what it knows. This is both, so a class writes one DisposeAsync and it runs.
/// </summary>
public interface ICleansUp : IAsyncLifetime, IAsyncDisposable
{
    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    Task IAsyncLifetime.DisposeAsync() => ((IAsyncDisposable)this).DisposeAsync().AsTask();
}

public sealed class CleansUpTests
{
    [Fact]
    public void Every_test_class_that_puts_things_away_is_one_xunit_will_ask_to()
    {
        var never = typeof(CleansUpTests).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.GetMethods().Any(method => method.IsDefined(typeof(FactAttribute), inherit: true)))
            .Where(type => type.IsAssignableTo(typeof(IAsyncDisposable)) && !type.IsAssignableTo(typeof(IAsyncLifetime)))
            .Select(type => type.Name);

        Assert.Empty(never);
    }
}
