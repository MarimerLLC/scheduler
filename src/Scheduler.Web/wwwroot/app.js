// For interactive pages: the browser's IANA time zone, e.g. to default the organizer's zone when composing.
window.scheduler = { timeZone: () => Intl.DateTimeFormat().resolvedOptions().timeZone };

// Progressive enhancement for static pages: shows each proposed time in the viewer's own zone, next to the
// organizer's, and fills zone fields marked data-viewer-zone with the viewer's zone. Pages work without it.
// Elements: <time datetime="UTC" data-viewer-local data-zone="Organizer/Zone" hidden>, <input data-viewer-zone>.
// Pages that already show the time in the viewer's own zone (a saved profile zone) leave the element out.
(() => {
    const showViewerTimes = () => {
        const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
        // A zone field for times the viewer types (suggesting a time) defaults to their own zone.
        for (const input of document.querySelectorAll('input[data-viewer-zone]')) {
            if (zone) input.value = zone;
        }
        for (const element of document.querySelectorAll('time[data-viewer-local]')) {
            if (!zone || element.dataset.zone === zone) {
                element.hidden = true;
                continue;
            }
            const when = new Date(element.dateTime);
            if (Number.isNaN(when.getTime())) continue;
            element.textContent = 'your browser: ' + when.toLocaleString(undefined, {
                weekday: 'short', month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit', timeZoneName: 'short',
            });
            element.hidden = false;
        }
    };

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', showViewerTimes);
    } else {
        showViewerTimes();
    }
    // Blazor's enhanced navigation swaps page content without a full load.
    window.Blazor?.addEventListener?.('enhancedload', showViewerTimes);
})();

// The profile time zone, for signed-in people only: the layout renders #tz-state with the saved zone (or none)
// and the antiforgery token. On the first sign-in the browser's zone is saved as the profile zone, then the
// page reloads so times show in it. When the browser travels to a different zone than the saved one, a notice
// offers to switch; the saved zone is never changed on its own, and a dismissal is remembered per pair of
// zones. Everything degrades to nothing without JavaScript.
(() => {
    const DISMISS_PREFIX = 'scheduler.tz-dismiss:';

    const postZone = (zone, mode) => {
        const marker = document.getElementById('tz-state');
        const token = marker === null ? undefined : marker.dataset.antiforgery;
        if (token === undefined) return Promise.resolve(null);
        const body = new URLSearchParams({ zone: zone, mode: mode });
        body.append(marker.dataset.antiforgeryField || '__RequestVerificationToken', token);
        return fetch('/account/time-zone', { method: 'POST', body: body, credentials: 'same-origin' })
            .then(response => (response.ok ? response.json() : null))
            .catch(() => null);
    };

    const showTravelNotice = (browser, saved) => {
        if (document.getElementById('tz-travel') !== null) return;
        const notice = document.createElement('div');
        notice.id = 'tz-travel';
        notice.className = 'notice';

        const text = document.createElement('span');
        text.className = 'notice-text';
        text.textContent = `Your browser is in ${browser}; times here are shown in ${saved} (your time zone). Switch to ${browser}?`;

        const switchButton = document.createElement('button');
        switchButton.type = 'button';
        switchButton.textContent = 'Switch';
        switchButton.addEventListener('click', () => {
            postZone(browser, 'set').then(result => {
                if (result !== null) window.location.reload();
            });
        });

        const keepButton = document.createElement('button');
        keepButton.type = 'button';
        keepButton.textContent = 'Keep';
        keepButton.addEventListener('click', () => {
            try {
                localStorage.setItem(DISMISS_PREFIX + browser + '|' + saved, '1');
            } catch { /* private mode or blocked storage: the notice just comes back */ }
            notice.remove();
        });

        notice.append(text, switchButton, keepButton);
        document.querySelector('main')?.prepend(notice);
    };

    const manageProfileZone = () => {
        const marker = document.getElementById('tz-state');
        if (marker === null || !marker.hasAttribute('data-signed-in')) return;
        const saved = marker.dataset.savedZone || '';
        const browser = Intl.DateTimeFormat().resolvedOptions().timeZone;
        if (browser === '') return;

        if (saved === '') {
            // First sign-in: save the browser's zone, then reload so times show in it. When nothing changed
            // (a zone was saved meanwhile, e.g. in another tab) there is nothing different to reload into.
            postZone(browser, 'default').then(result => {
                if (result !== null && result.changed === true) window.location.reload();
            });
            return;
        }
        if (saved === browser) return;

        // Travel: never change the saved zone on its own; offer to switch, and remember a "Keep" for this
        // pair of browser/saved zones so it doesn't nag.
        let dismissed = false;
        try {
            dismissed = localStorage.getItem(DISMISS_PREFIX + browser + '|' + saved) !== null;
        } catch { /* no storage: show the notice anyway */ }
        if (!dismissed) showTravelNotice(browser, saved);
    };

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', manageProfileZone);
    } else {
        manageProfileZone();
    }
    window.Blazor?.addEventListener?.('enhancedload', manageProfileZone);
})();

// StatusNotice on static pages: interactive pages close a notice themselves; on a page that only posts forms, the
// close button stays hidden unless this script is here to handle it.
(() => {
    const showDismissButtons = () => {
        for (const button of document.querySelectorAll('[data-notice-dismiss][hidden]')) {
            button.hidden = false;
        }
    };

    document.addEventListener('click', event => {
        const button = event.target instanceof Element ? event.target.closest('[data-notice-dismiss]') : null;
        button?.closest('.notice')?.remove();
    });

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', showDismissButtons);
    } else {
        showDismissButtons();
    }
    window.Blazor?.addEventListener?.('enhancedload', showDismissButtons);
})();
