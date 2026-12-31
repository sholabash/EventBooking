// "Sign in with Google" button (Google Identity Services). Google gives us a signed ID token,
// which we pass to .NET; the API verifies it. Nothing here is trusted on its own.
window.bashGoogle = {
    render: function (elementId, clientId, dotNetRef) {
        const start = Date.now();
        (function tryRender() {
            const el = document.getElementById(elementId);
            if (window.google && google.accounts && google.accounts.id && el) {
                google.accounts.id.initialize({
                    client_id: clientId,
                    callback: function (response) { dotNetRef.invokeMethodAsync('OnGoogleCredential', response.credential); },
                    ux_mode: 'popup',
                    cancel_on_tap_outside: true
                });
                el.innerHTML = '';
                google.accounts.id.renderButton(el, { theme: 'outline', size: 'large', text: 'continue_with', shape: 'pill', width: 320 });
                return;
            }
            if (Date.now() - start < 10000) setTimeout(tryRender, 200); // the Google script loads async
        })();
    }
};
