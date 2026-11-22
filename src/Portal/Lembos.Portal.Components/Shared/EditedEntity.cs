namespace Lembos.Portal.Components.Shared;

/// <summary>
/// What the open sheet edits, so that the sheet can find out when the entity changed underneath it.
/// </summary>
/// <remarks>
/// One per circuit. A dialog is opened with its values captured, and a page that re-reads itself never reaches into
/// it. So a sheet with unsaved edits is never reloaded over the person typing. That half of the rule comes for free.
/// The other half is that the sheet tells the person. The page notes here which entity it opens a dialog on, and at
/// which concurrency token. The sheet follows that id for as long as it is open, and an announcement of a newer token
/// becomes a line at the top of the form. The save still goes, with the token noted here, and the server refuses it
/// when that token is no longer current (ADR008).
/// </remarks>
public sealed class EditedEntity
{
    public Guid? Id { get; private set; }

    public long? ConcurrencyToken { get; private set; }

    private bool _savedSinceOpened;

    /// <summary>
    /// The concurrency token that a command sent from the open sheet expects, when it edits <paramref name="id"/>.
    /// Null for an entity that the sheet was not opened on. Such a command then expects no token (ADR008).
    /// </summary>
    /// <remarks>
    /// Keyed by id, because a page opens sheets on more than its own entity (a component page edits its instance
    /// specs), and the token noted here is the page entity's. Sent for any other entity, it would get a save refused
    /// although nobody else changed that entity.
    /// </remarks>
    public long? ConcurrencyTokenOf(Guid id) => Id == id && !_savedSinceOpened ? ConcurrencyToken : null;

    /// <summary>
    /// Notes that the open sheet's own save succeeded, for a sheet that stays open to save again.
    /// </summary>
    /// <remarks>
    /// The sheet's token is then one change behind the server's, because of the sheet's own change, and the sheet is
    /// not told the new token. Expecting the old token would refuse its next save as if somebody else had changed the
    /// entity. Expecting no token gives up the check for the rest of this sheet, which is better than failing the
    /// person using it.
    /// </remarks>
    public void Saved(Guid id)
    {
        if (Id == id)
            _savedSinceOpened = true;
    }

    /// <summary>
    /// Notes which entity a dialog is about to be opened on. Disposing the result forgets it, unless another dialog
    /// has taken over since.
    /// </summary>
    public IDisposable Open(Guid id, long? concurrencyToken)
    {
        Id = id;
        ConcurrencyToken = concurrencyToken;
        _savedSinceOpened = false;

        return new Closing(this, id);
    }

    private sealed class Closing(EditedEntity edited, Guid id) : IDisposable
    {
        public void Dispose()
        {
            if (edited.Id == id)
            {
                edited.Id = null;
                edited.ConcurrencyToken = null;
                edited._savedSinceOpened = false;
            }
        }
    }
}
