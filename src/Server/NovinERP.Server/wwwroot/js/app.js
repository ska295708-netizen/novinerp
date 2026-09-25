// توابع کمکی سمت کلاینت نوین ERP
window.novin = {
    downloadFile: async (fileName, contentType, streamRef) => {
        const buffer = await streamRef.arrayBuffer();
        const blob = new Blob([buffer], { type: contentType });
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = fileName ?? 'download';
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    },
    toggleFullscreen: () => {
        if (!document.fullscreenElement) document.documentElement.requestFullscreen?.();
        else document.exitFullscreen?.();
    },
    getPref: (key) => { try { return localStorage.getItem('novin.' + key); } catch { return null; } },
    setPref: (key, value) => { try { localStorage.setItem('novin.' + key, value); } catch { } },
    prefersDark: () => window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches,
    beep: (freq = 880, ms = 250) => {
        try {
            const ctx = new (window.AudioContext || window.webkitAudioContext)();
            const o = ctx.createOscillator();
            o.frequency.value = freq;
            o.connect(ctx.destination);
            o.start();
            setTimeout(() => { o.stop(); ctx.close(); }, ms);
        } catch { }
    },
    print: () => window.print()
};
