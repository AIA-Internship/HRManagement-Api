(function () {
    const TOKEN_KEY = "aia_access_token";
    const LEGACY_TOKEN_KEY = "aia_jwt_token";
    const USER_KEY = "aia_user_profile";
    const LEGACY_USER_KEY = "aia_user_info";
    const EXPIRY_KEY = "aia_token_expiry";
    const LEGACY_EXPIRY_KEY = "aia_auth_expiry";

    let logoutTimer = null;

    function pickStore() {
        const stores = [localStorage, sessionStorage];
        for (const store of stores) {
            if (store.getItem(TOKEN_KEY) || store.getItem(LEGACY_TOKEN_KEY)) {
                return store;
            }
        }
        return null;
    }

    function parseExpiry(store) {
        if (!store) return 0;
        const raw = store.getItem(EXPIRY_KEY) || store.getItem(LEGACY_EXPIRY_KEY) || "0";
        const parsed = parseInt(raw, 10);
        return Number.isFinite(parsed) ? parsed : 0;
    }

    function parseUser(store) {
        if (!store) return null;
        try {
            return JSON.parse(store.getItem(USER_KEY) || store.getItem(LEGACY_USER_KEY) || "null");
        } catch {
            return null;
        }
    }

    window.aiaAuth = {
        set: function (token, payload, rememberMe) {
            const useSession = rememberMe === false;
            const store = useSession ? sessionStorage : localStorage;
            const other = useSession ? localStorage : sessionStorage;

            const defaultExpiry = rememberMe
                ? Date.now() + 7 * 24 * 60 * 60 * 1000
                : Date.now() + 60 * 60 * 1000;
            const expiryTimeMs = payload && payload.exp ? payload.exp * 1000 : defaultExpiry;

            store.setItem(TOKEN_KEY, token);
            store.setItem(LEGACY_TOKEN_KEY, token);
            store.setItem(USER_KEY, JSON.stringify(payload || {}));
            store.setItem(LEGACY_USER_KEY, JSON.stringify(payload || {}));
            store.setItem(EXPIRY_KEY, expiryTimeMs.toString());
            store.setItem(LEGACY_EXPIRY_KEY, expiryTimeMs.toString());

            [TOKEN_KEY, LEGACY_TOKEN_KEY, USER_KEY, LEGACY_USER_KEY, EXPIRY_KEY, LEGACY_EXPIRY_KEY].forEach(k => {
                other.removeItem(k);
            });

            this.scheduleExpiryRedirect(expiryTimeMs);
        },

        get: function () {
            const store = pickStore();
            if (!store) return null;

            const token = store.getItem(TOKEN_KEY) || store.getItem(LEGACY_TOKEN_KEY);
            const expiry = parseExpiry(store);

            if (!token || !expiry) return null;
            if (Date.now() >= expiry) {
                this.clear();
                return null;
            }

            store.setItem(TOKEN_KEY, token);
            store.setItem(LEGACY_TOKEN_KEY, token);

            return {
                token: token,
                user: parseUser(store) || {},
                expiresAt: expiry
            };
        },

        isExpired: function () {
            return this.get() === null;
        },

        getToken: function () {
            return this.get()?.token || null;
        },

        getUserInfo: function () {
            return this.get()?.user || null;
        },

        clear: function () {
            if (logoutTimer) clearTimeout(logoutTimer);
            [localStorage, sessionStorage].forEach(store => {
                [TOKEN_KEY, LEGACY_TOKEN_KEY, USER_KEY, LEGACY_USER_KEY, EXPIRY_KEY, LEGACY_EXPIRY_KEY].forEach(k => {
                    store.removeItem(k);
                });
            });
        },

        signOut: function () {
            this.clear();
            window.location.href = "/Account/Login";
        },

        scheduleExpiryRedirect: function (expiryTimeMs) {
            if (logoutTimer) clearTimeout(logoutTimer);

            const delay = expiryTimeMs - Date.now();
            if (delay <= 0) {
                this.clear();
                window.location.href = "/Account/Login";
                return;
            }

            logoutTimer = setTimeout(() => {
                this.clear();
                window.location.href = "/Account/Login?sessionExpired=true";
            }, delay);
        },

        init: function () {
            const session = this.get();
            if (session) {
                this.scheduleExpiryRedirect(session.expiresAt);
            }

            window.addEventListener("storage", (event) => {
                if ((event.key === TOKEN_KEY || event.key === LEGACY_TOKEN_KEY) && event.newValue === null) {
                    this.clear();
                    window.location.href = "/Account/Login";
                }
            });
        }
    };

    window.aiaAuth.init();
})();
