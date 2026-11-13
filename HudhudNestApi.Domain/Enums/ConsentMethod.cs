namespace HudhudNestApi.Domain.Enums
{
    /// <summary>
    /// How a consent (or its withdrawal) was expressed. Stored next to every consent event so the
    /// record proves not only who and when, but by which action (GDPR Art. 7(1): the controller must be
    /// able to demonstrate consent).
    /// </summary>
    public enum ConsentMethod
    {
        /// <summary>The person checked a box that was not pre-checked and submitted the form.</summary>
        UncheckedCheckbox = 1,

        /// <summary>Google/Apple sign-in, where the page states that continuing means accepting the documents.</summary>
        SocialSignInNotice = 2,

        /// <summary>The person opened the link in the confirmation e-mail (double opt-in).</summary>
        EmailConfirmationLink = 3,

        /// <summary>The person used the unsubscribe link (no sign-in needed).</summary>
        UnsubscribeLink = 4,

        /// <summary>The person changed the setting while signed in.</summary>
        AccountSettings = 5,

        /// <summary>Withdrawn as part of executing an account deletion.</summary>
        AccountDeletion = 6,

        /// <summary>A retention rule acted (e.g. the e-mail address of an old withdrawal was erased).</summary>
        RetentionPolicy = 7,

        /// <summary>The in-app prompt shown to a signed-in user after a material change of a legal document.</summary>
        UpdatePrompt = 8,
    }
}
