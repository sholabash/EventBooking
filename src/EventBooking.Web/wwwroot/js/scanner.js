// Camera QR scanning for the organizer's check-in page.
// Uses the open-source html5-qrcode library, downloaded from a CDN the first time it's needed.
// Blazor calls start() / stop(); on each successful read we call back into C# (OnCodeScanned).
window.qrScanner = (() => {
    let scanner = null;
    let lastCode = "";
    let lastTime = 0;

    function loadLibrary() {
        if (window.Html5Qrcode) return Promise.resolve();
        return new Promise((resolve, reject) => {
            const script = document.createElement("script");
            script.src = "https://unpkg.com/html5-qrcode@2.3.8/html5-qrcode.min.js";
            script.onload = resolve;
            script.onerror = () => reject(new Error("Could not load the QR scanner library."));
            document.head.appendChild(script);
        });
    }

    return {
        async start(elementId, dotnetRef) {
            await loadLibrary();
            scanner = new Html5Qrcode(elementId);
            await scanner.start(
                { facingMode: "environment" },          // back camera on phones
                { fps: 10, qrbox: { width: 240, height: 240 } },
                (text) => {
                    // The camera sees the same code many times a second: report it once per 3 s.
                    const now = Date.now();
                    if (text === lastCode && now - lastTime < 3000) return;
                    lastCode = text; lastTime = now;
                    dotnetRef.invokeMethodAsync("OnCodeScanned", text);
                },
                () => { /* no QR in this frame - ignore */ });
        },
        async stop() {
            if (scanner) {
                try { await scanner.stop(); } catch { }
                scanner = null;
            }
        }
    };
})();
