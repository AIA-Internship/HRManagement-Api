/**
 * Shared client-side navigation history for the Timesheet module.
 * Scopes history per Timesheet area ('employee' | 'supervisor') in sessionStorage
 * so Back / Discard / Cancel actions return to the actual previous Timesheet page
 * without looping or redirecting out to unrelated modules.
 */
(function (root) {
    'use strict';

    const STORAGE_KEY = 'aia_timesheet_nav_stack';
    const MAX_STACK_ENTRIES = 25;

    function createTimesheetNavigation(env) {
        const win = env?.window || (typeof window !== 'undefined' ? window : null);
        const doc = env?.document || (typeof document !== 'undefined' ? document : null);
        const storage = env?.sessionStorage || win?.sessionStorage || null;
        const perf = env?.performance || win?.performance || null;

        function getLocation() {
            return env?.location || win?.location || null;
        }

        function getTimesheetArea(pathname) {
            const lower = String(pathname || '').toLowerCase();
            if (lower.startsWith('/timesheet/employee')) return 'employee';
            if (lower.startsWith('/timesheet/supervisor')) return 'supervisor';
            return null;
        }

        function normalizeTimesheetUrl(urlStr) {
            const loc = getLocation();
            if (!urlStr || !loc?.origin) return null;

            try {
                const parsed = new URL(urlStr, loc.origin);
                if (parsed.origin !== loc.origin) return null;

                const area = getTimesheetArea(parsed.pathname);
                if (!area) return null;

                return {
                    full: `${parsed.pathname}${parsed.search}${parsed.hash}`,
                    pathname: parsed.pathname.toLowerCase(),
                    area
                };
            } catch {
                return null;
            }
        }

        function readStack() {
            if (!storage) return [];
            try {
                const raw = storage.getItem(STORAGE_KEY);
                if (!raw) return [];
                const parsed = JSON.parse(raw);
                return Array.isArray(parsed) ? parsed.filter(item => typeof item === 'string') : [];
            } catch {
                return [];
            }
        }

        function writeStack(stack) {
            if (!storage) return;
            try {
                const trimmed = stack.slice(-MAX_STACK_ENTRIES);
                storage.setItem(STORAGE_KEY, JSON.stringify(trimmed));
            } catch {
                // Ignore storage quota or private-mode restrictions.
            }
        }

        function getSameAreaReferrer(current) {
            const rawReferrer = doc?.referrer;
            if (!rawReferrer || !current) return { sameArea: false, hasReferrer: false, entry: null };

            const loc = getLocation();
            try {
                const parsed = new URL(rawReferrer, loc?.origin);
                const normalized = normalizeTimesheetUrl(parsed.href);
                if (!normalized || normalized.area !== current.area) {
                    return { sameArea: false, hasReferrer: true, entry: null };
                }
                return { sameArea: true, hasReferrer: true, entry: normalized };
            } catch {
                return { sameArea: false, hasReferrer: true, entry: null };
            }
        }

        function detectBackForward(options) {
            if (options?.isBackForward) return true;
            try {
                const navEntries = perf?.getEntriesByType?.('navigation');
                return Array.isArray(navEntries) && navEntries[0]?.type === 'back_forward';
            } catch {
                return false;
            }
        }

        function recordCurrentPage(options = {}) {
            const loc = getLocation();
            const current = normalizeTimesheetUrl(loc?.href);
            if (!current) return;

            const isBackForward = detectBackForward(options);
            const referrerInfo = getSameAreaReferrer(current);

            // Entering Timesheet from another module or role area resets the Timesheet stack.
            if (referrerInfo.hasReferrer && !referrerInfo.sameArea && !isBackForward) {
                writeStack([current.full]);
                return;
            }

            const stack = readStack()
                .map(normalizeTimesheetUrl)
                .filter(item => item && item.area === current.area)
                .map(item => item.full);

            if (stack.length === 0 && referrerInfo.sameArea && referrerInfo.entry.pathname !== current.pathname) {
                stack.push(referrerInfo.entry.full);
            }

            const top = stack.length > 0 ? normalizeTimesheetUrl(stack[stack.length - 1]) : null;
            const prev = stack.length >= 2 ? normalizeTimesheetUrl(stack[stack.length - 2]) : null;

            if (top && top.pathname === current.pathname) {
                stack[stack.length - 1] = current.full;
            } else if (isBackForward && prev && prev.pathname === current.pathname) {
                stack.pop();
                stack[stack.length - 1] = current.full;
            } else {
                stack.push(current.full);
            }

            writeStack(stack);
        }

        function replaceCurrent(urlStr) {
            const loc = getLocation();
            const current = normalizeTimesheetUrl(loc?.href);
            const replacement = normalizeTimesheetUrl(urlStr);
            if (!current || !replacement) return;
            if (replacement.area !== current.area || replacement.pathname !== current.pathname) return;

            const stack = readStack()
                .map(normalizeTimesheetUrl)
                .filter(item => item && item.area === current.area)
                .map(item => item.full);

            const top = stack.length > 0 ? normalizeTimesheetUrl(stack[stack.length - 1]) : null;
            if (top && top.pathname === current.pathname) {
                stack[stack.length - 1] = replacement.full;
            } else {
                stack.push(replacement.full);
            }
            writeStack(stack);
        }

        function resolveFallback(fallbackUrl, currentArea) {
            const normalizedFallback = normalizeTimesheetUrl(fallbackUrl);
            if (normalizedFallback && normalizedFallback.area === currentArea) {
                return normalizedFallback.full;
            }
            return currentArea === 'supervisor'
                ? '/Timesheet/Supervisor/Dashboard'
                : '/Timesheet/Employee/Dashboard';
        }

        function getTimesheetPreviousUrl(fallbackUrl) {
            const loc = getLocation();
            const current = normalizeTimesheetUrl(loc?.href);
            if (!current) {
                return resolveFallback(fallbackUrl, 'employee');
            }

            const stack = readStack()
                .map(normalizeTimesheetUrl)
                .filter(item => item && item.area === current.area);

            for (let i = stack.length - 1; i >= 0; i--) {
                if (stack[i].pathname !== current.pathname) {
                    return stack[i].full;
                }
            }

            const referrerInfo = getSameAreaReferrer(current);
            if (referrerInfo.sameArea && referrerInfo.entry.pathname !== current.pathname) {
                return referrerInfo.entry.full;
            }

            return resolveFallback(fallbackUrl, current.area);
        }

        function timesheetGoBack(fallbackUrl) {
            const loc = getLocation();
            const current = normalizeTimesheetUrl(loc?.href);
            if (!current) {
                const target = resolveFallback(fallbackUrl, 'employee');
                if (loc) loc.href = target;
                return undefined;
            }

            const stack = readStack()
                .map(normalizeTimesheetUrl)
                .filter(item => item && item.area === current.area);

            while (stack.length > 0 && stack[stack.length - 1].pathname === current.pathname) {
                stack.pop();
            }

            writeStack(stack.map(item => item.full));

            let target = null;
            if (stack.length > 0) {
                const top = stack[stack.length - 1];
                if (top.pathname !== current.pathname) {
                    target = top.full;
                }
            }

            if (!target) {
                const referrerInfo = getSameAreaReferrer(current);
                if (referrerInfo.sameArea && referrerInfo.entry.pathname !== current.pathname) {
                    target = referrerInfo.entry.full;
                }
            }

            if (!target) {
                target = resolveFallback(fallbackUrl, current.area);
            }

            if (loc) {
                loc.href = target;
            }
            return undefined;
        }

        return {
            STORAGE_KEY,
            getTimesheetArea,
            normalizeTimesheetUrl,
            recordCurrentPage,
            replaceCurrent,
            getTimesheetPreviousUrl,
            timesheetGoBack
        };
    }

    if (typeof window !== 'undefined') {
        const nav = createTimesheetNavigation({ window, document, sessionStorage: window.sessionStorage, performance: window.performance, location: window.location });
        nav.recordCurrentPage();

        window.addEventListener('pageshow', function (event) {
            if (event && event.persisted) {
                nav.recordCurrentPage({ isBackForward: true });
            }
        });

        window.timesheetNav = nav;
        window.timesheetGoBack = nav.timesheetGoBack;
        window.getTimesheetPreviousUrl = nav.getTimesheetPreviousUrl;
    }

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = { createTimesheetNavigation };
    }
})(typeof globalThis !== 'undefined' ? globalThis : this);
