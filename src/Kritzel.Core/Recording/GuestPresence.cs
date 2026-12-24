namespace Kritzel.Core.Recording;

public enum GuestState
{
    /// <summary>Not in the call yet: no page, a page before the call, or a lobby.</summary>
    Outside,
    Joined,
    /// <summary>It was in the call, and nothing says any more that it still is.</summary>
    Unknown,
    /// <summary>It was in the call and is not any more.</summary>
    Gone,
}

/// <summary>
/// Whether the guest is in the call, as far as anything says so.
/// </summary>
/// <remarks>
/// <para>
/// There are two witnesses. The page is one where a sign for "in the call" has
/// been seen on it, which is so for Zoom alone. The person is the other, with a
/// button, and the only one in Teams and Meet; it is also the way out should
/// Zoom's page change. A lobby and a removal have no known sign on any platform,
/// so there is no state that claims to know one: a guest in a lobby is outside,
/// and one that was removed is missed by its sign.
/// </para>
/// <para>
/// Recording follows <see cref="IsJoined"/>. Whenever nobody vouches for the
/// guest, the answer is no.
/// </para>
/// </remarks>
/// <param name="pageCanTell">Whether a sign for "in the call" is known for this platform.</param>
public sealed class GuestPresence(bool pageCanTell)
{
    /// <summary>How long the sign may be missing. Pages redraw their buttons, and a click on "Leave" opens a menu over them.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private DateTimeOffset? lastLook;
    private DateTimeOffset lastSign;
    /// <summary>Set when the person says the guest is gone while its sign is still there: the person is right until the sign went and came again.</summary>
    private bool signDoubted;

    public GuestState State { get; private set; } = GuestState.Outside;
    public bool IsJoined => State == GuestState.Joined;
    /// <summary>Whether it is the person's word, not the page, that the guest is in the call.</summary>
    public bool OnPersonsWord { get; private set; }
    public bool PageCanTell => pageCanTell;

    public event EventHandler? Changed;

    /// <summary>One look at the page, every two seconds. A page that did not answer shows no sign.</summary>
    public void Look(bool signSeen, DateTimeOffset now)
    {
        var slept = lastLook is { } last && now - last >= RecordingCoordinator.FrozenGap;
        lastLook = now;
        // The computer slept, and its connections did not last. Neither the
        // person's word nor a page drawn before the sleep holds after it.
        if (slept && IsJoined)
        {
            Enter(GuestState.Unknown);
            return;
        }
        if (!pageCanTell) return;
        if (!signSeen)
        {
            signDoubted = false;
            if (IsJoined && !OnPersonsWord && now - lastSign >= Patience) Enter(GuestState.Unknown);
            return;
        }
        if (signDoubted) return;
        lastSign = now;
        if (!IsJoined) Enter(GuestState.Joined);
    }

    /// <summary>The person sees the guest in the call. It counts until something ends it, whatever the page shows.</summary>
    public void SaidJoined()
    {
        signDoubted = false;
        Enter(GuestState.Joined, onPersonsWord: true);
    }

    public void SaidGone()
    {
        signDoubted = true;
        if (State != GuestState.Outside) Enter(GuestState.Gone);
    }

    /// <summary>The page went to another address or began anew, and with it the call it was in.</summary>
    public void PageLeft()
    {
        if (State != GuestState.Outside) Enter(GuestState.Gone);
    }

    /// <summary>The page's process ended. That is no proof either way about the call, so nobody knows.</summary>
    public void PageDied()
    {
        if (IsJoined) Enter(GuestState.Unknown);
    }

    /// <summary>The window is closed, and the guest with it, whether or not it ever got in.</summary>
    public void Closed() => Enter(GuestState.Gone);

    private void Enter(GuestState state, bool onPersonsWord = false)
    {
        if (State == state && OnPersonsWord == onPersonsWord) return;
        State = state;
        OnPersonsWord = onPersonsWord;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
