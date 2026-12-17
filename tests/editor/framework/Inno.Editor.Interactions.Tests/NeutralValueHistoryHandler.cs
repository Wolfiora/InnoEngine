using System;

namespace Inno.Editor.Interactions.Tests;

[EditorHistoryHandler(NeutralValueHistoryHandler.KIND)]
public sealed class NeutralValueHistoryHandler : EditorHistoryHandler
{
    public const string KIND = "tests/neutral-values";

    public static EditorHistoryChange CreateChange(
        int slot,
        int before,
        int after,
        string? mergeKey = null
    ) {
        var bytes = new byte[sizeof(int) * 3];
        BitConverter.GetBytes(slot).CopyTo(bytes, 0);
        BitConverter.GetBytes(before).CopyTo(bytes, sizeof(int));
        BitConverter.GetBytes(after).CopyTo(bytes, sizeof(int) * 2);
        return new EditorHistoryChange(KIND, EditorHistoryPayload.FromBytes(bytes), mergeKey);
    }

    protected override void Validate(EditorHistoryChange change)
    {
        if (change.payload.ReadBytes().Length < sizeof(int) * 3)
        {
            throw new ArgumentException("The neutral value payload has an invalid length.");
        }
    }

    protected override EditorHistoryAvailability Query(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) => change.payload.length >= sizeof(int) * 3
         ? EditorHistoryAvailability.Available()
         : EditorHistoryAvailability.Unavailable("The neutral value payload is truncated.");

    protected override EditorHistoryResult Apply(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        byte[] bytes = change.payload.ReadBytes();
        HistoryValues values = context.editor.services.Get<HistoryValues>();
        values.applicationCount++;
        int slot = BitConverter.ToInt32(bytes, 0);
        if (values.IsBlocked(slot, direction))
        {
            return EditorHistoryResult.Failure($"Slot {slot} is blocked for {direction}.");
        }
        int offset = direction == EditorHistoryDirection.Undo ? sizeof(int) : sizeof(int) * 2;
        values.SetValue(slot, BitConverter.ToInt32(bytes, offset));
        return EditorHistoryResult.Success();
    }

    protected override bool TryMerge(
        EditorHistoryChange older,
        EditorHistoryChange newer,
        out EditorHistoryChange? merged
    ) {
        byte[] olderBytes = older.payload.ReadBytes();
        byte[] newerBytes = newer.payload.ReadBytes();
        int slot = BitConverter.ToInt32(olderBytes, 0);
        if (slot != BitConverter.ToInt32(newerBytes, 0))
        {
            merged = null;
            return false;
        }

        merged = CreateChange(
            slot,
            BitConverter.ToInt32(olderBytes, sizeof(int)),
            BitConverter.ToInt32(newerBytes, sizeof(int) * 2),
            older.mergeKey
        );
        return true;
    }
}
