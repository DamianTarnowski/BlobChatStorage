window.blobFiles = {
    async save(name, reference) {
        const url = URL.createObjectURL(new Blob([await reference.arrayBuffer()]));
        const link = document.createElement('a');
        link.href = url;
        link.download = name;
        document.body.append(link);
        try { link.click(); }
        finally {
            link.remove();
            setTimeout(() => URL.revokeObjectURL(url), 1000);
        }
    }
};

// Retain the actual File, not a mutable input element. Each request reads one slice.
window.blobFiles.capture = element => {
    const file = element.files[0];
    element.value = "";
    if (!file) throw new Error("Brak pliku.");
    return {
        async read(offset, length) {
            return new Uint8Array(await file.slice(offset, offset + length).arrayBuffer());
        },
        async stamp() {
            if (!globalThis.crypto?.subtle) return "";
            const digest = await crypto.subtle.digest("SHA-256", await file.arrayBuffer());
            return Array.from(new Uint8Array(digest), b => b.toString(16).padStart(2, "0")).join("");
        }
    };
};

// Keep no file bytes or file names between page loads. Storage can be disabled.
window.blobFiles.bookmark = (key, value) => {
    try {
        if (value === null) sessionStorage.removeItem(key);
        else if (value !== undefined) sessionStorage.setItem(key, value);
        return sessionStorage.getItem(key);
    } catch { return null; }
};
