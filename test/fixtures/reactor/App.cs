using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Layout;
using static Microsoft.UI.Reactor.Factories;

// Read by the DevTools Reactor E2E specs: renaming a component, hook or variable fails them.
ReactorApp.Run<App>("ReactorFixture");

class App : Component
{
    public override Element Render()
    {
        var heading = TextBlock("Reactor fixture").Foreground(Theme.AccentText);
        return VStack(
            heading,
            Component<Counter, CounterProps>(new CounterProps("Clicks")),
            Component<LoginForm>(),
            Component<TaskList>());
    }
}

record CounterProps(string Label);

class Counter : Component<CounterProps>
{
    public override Element Render()
    {
        var (count, setCount) = UseState(0);
        var countText = TextBlock($"{Props.Label}: {count}");
        var incrementButton = Button("+1", () => setCount(count + 1)).Width(120);
        return VStack(countText, incrementButton);
    }
}

class LoginForm : Component
{
    public override Element Render()
    {
        var (userName, setUserName) = UseState("ada");
        var (password, setPassword) = UseState("");
        return VStack(TextBox(userName, setUserName), PasswordBox(password, setPassword));
    }
}

class TaskList : Component
{
    private static readonly string[] Tasks = ["t1", "t2", "t3"];

    public override Element Render()
    {
        return VStack(ForEach(Tasks, task => TextBlock(task) with { Key = task }));
    }
}
