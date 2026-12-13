using System;
using System.IO;
using Avalonia.Controls;
using Xunit;
using Inno.Core.Input;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia.Tests;

public sealed class AvaloniaPanelLifetimeTests
{
    [Fact]
    public void ClosingOlderPanelDetachesOnlyItsViewAndReopeningDoesNotRetainSubscriptions()
    {
        DirectoryInfo project = Directory.CreateTempSubdirectory("InnoEditorPanels");
        try
        {
            var keyboard = new EditorKeyboardPolicy(KeyModifier.Control, "Super");
            var context = new EditorContext(project.FullName, keyboard);
            var changes = new Changes();
            var older = new ViewPanel(changes);
            var newer = new ViewPanel(changes);
            older.Attach(context);
            older.UpdateVisibility(context);
            Assert.Throws<InvalidOperationException>(() => older.Attach(context));
            var duplicate = new SharedViewPanel(older.current);
            duplicate.Attach(context);
            Assert.Throws<InvalidOperationException>(() => duplicate.UpdateVisibility(context));
            duplicate.Detach(context);
            newer.Attach(context);
            newer.UpdateVisibility(context);
            changes.Notify();
            Assert.Equal(1, older.notifications);
            Assert.Equal(1, newer.notifications);

            older.Detach(context);
            Assert.Throws<InvalidOperationException>(() => older.Draw(context));
            changes.Notify();
            Assert.Equal(1, older.notifications);
            Assert.Equal(2, newer.notifications);
            newer.Detach(context);

            var reopened = new EditorContext(project.FullName, keyboard);
            older.Attach(reopened);
            older.UpdateVisibility(reopened);
            changes.Notify();
            Assert.Equal(2, older.notifications);
            Assert.Equal(2, newer.notifications);
            older.Detach(reopened);
            changes.Notify();
            Assert.Equal(2, older.notifications);
        }
        finally
        {
            project.Delete(recursive: true);
        }
    }

    private sealed class Changes
    {
        internal event Action? changed;

        internal void Notify() => changed?.Invoke();
    }

    private sealed class ViewPanel(Changes changes) : AvaloniaViewPanel<Control>
    {
        internal int notifications { get; private set; }

        internal Control current { get; private set; } = null!;

        /// <inheritdoc/>
        protected override Control CreateView(EditorContext context)
        {
            current = new SubscribedView(changes, () => notifications++);
            return current;
        }
    }

    private sealed class SharedViewPanel(Control view) : AvaloniaViewPanel<Control>
    {
        /// <inheritdoc/>
        protected override Control CreateView(EditorContext context) => view;
    }

    private sealed class SubscribedView : Control, IDisposable
    {
        private readonly Changes m_changes;
        private readonly Action m_onChanged;

        internal SubscribedView(
            Changes changes,
            Action onChanged
        ) {
            m_changes = changes;
            m_onChanged = onChanged;
            changes.changed += onChanged;
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            Assert.Null(Parent);
            m_changes.changed -= m_onChanged;
        }
    }
}
