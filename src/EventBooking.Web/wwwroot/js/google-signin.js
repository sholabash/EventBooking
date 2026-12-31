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
                // Google allows 200-400px; fit the box so it never overflows a phone screen.
                const box = el.parentElement || el; // the button div itself shrinks to its content, so measure its box
                const width = Math.max(200, Math.min(400, Math.floor(box.clientWidth || 320)));
                google.accounts.id.renderButton(el, { theme: 'outline', size: 'large', text: 'continue_with', shape: 'pill', width });
                return;
            }
            if (Date.now() - start < 10000) setTimeout(tryRender, 200); // the Google script loads async
        })();
    }
};
