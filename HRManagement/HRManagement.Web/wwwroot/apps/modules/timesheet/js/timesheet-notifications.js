/**
 * Timesheet Notifications (Header Bell Dropdown)
 * Backed by dbo.Notifications (notif_module = 'TIMESHEET') via API.
 */
(function () {
    'use strict';

    const POLL_INTERVAL_MS = 60_000;
    let currentNotifications = [];
    let pollTimerId = null;

    function escapeHtml(value) {
        return String(value ?? '').replace(/[&<>"']/g, ch => ({
            '&': '&amp;',
            '<': '&lt;',
            '>': '&gt;',
            '"': '&quot;',
            "'": '&#39;'
        })[ch]);
    }

    function getCurrentUserRole(user) {
        if (!user) return '';
        const role = user.role
            || user.roles
            || user.Role
            || user['http://schemas.microsoft.com/ws/2008/06/identity/claims/role']
            || user['http://schemas.xmlsoap.org/ws/2005/05/identity/claims/role'];
        const roleValue = Array.isArray(role) ? role[0] : role;
        return typeof roleValue === 'string' ? roleValue.trim().toLowerCase() : '';
    }

    function isSupervisorUser(user) {
        return getCurrentUserRole(user) === 'supervisor';
    }

    function getApiBaseUrl() {
        return (window.timesheetApiBaseUrl || 'https://localhost:7089').replace(/\/+$/, '');
    }

    function updateBadge(unreadCount) {
        const badge = document.getElementById('ts_notif_badge');
        if (!badge) return;
        if (unreadCount > 0) {
            badge.textContent = unreadCount > 99 ? '99+' : String(unreadCount);
            badge.classList.remove('d-none');
        } else {
            badge.textContent = '0';
            badge.classList.add('d-none');
        }
    }

    function renderEmptyState(message, subtitle) {
        const listEl = document.getElementById('ts_notif_list');
        if (!listEl) return;
        listEl.innerHTML = `
            <div class="d-flex flex-column align-items-center justify-content-center text-center py-8 px-4">
                <div class="symbol symbol-45px mb-3">
                    <span class="symbol-label bg-light text-muted rounded-circle">
                        <i class="bi bi-bell-slash fs-3"></i>
                    </span>
                </div>
                <div class="fw-bold text-gray-800 fs-6">${escapeHtml(message)}</div>
                <div class="text-muted fs-7 mt-1">${escapeHtml(subtitle)}</div>
            </div>
        `;
    }

    async function markNotificationRead(id) {
        const session = window.aiaAuth?.get();
        if (!session?.token || !id) return;

        try {
            await fetch(`${getApiBaseUrl()}/api/timesheet/supervisor/notifications/${encodeURIComponent(id)}/read`, {
                method: 'POST',
                keepalive: true,
                headers: {
                    'Authorization': `Bearer ${session.token}`
                }
            });
        } catch {
            // Non-blocking: navigation continues
        }
    }

    async function markAllNotificationsRead() {
        const session = window.aiaAuth?.get();
        if (!session?.token) return false;

        try {
            const response = await fetch(`${getApiBaseUrl()}/api/timesheet/supervisor/notifications/read-all`, {
                method: 'POST',
                headers: {
                    'Authorization': `Bearer ${session.token}`
                }
            });
            return response.ok;
        } catch {
            return false;
        }
    }

    function renderNotifications(notifications, unreadCountOverride) {
        const items = Array.isArray(notifications) ? notifications : [];
        currentNotifications = items;

        const computedUnread = items.filter(n => !(n.isRead ?? n.IsRead ?? false)).length;
        const unreadCount = Number.isFinite(unreadCountOverride) ? unreadCountOverride : computedUnread;

        updateBadge(unreadCount);

        const countLabel = document.getElementById('ts_notif_count_label');
        if (countLabel) {
            countLabel.classList.remove('d-none');
            if (unreadCount > 0) {
                countLabel.textContent = `${unreadCount} unread notification${unreadCount === 1 ? '' : 's'}`;
            } else if (items.length > 0) {
                countLabel.textContent = `${items.length} recent • All caught up`;
            } else {
                countLabel.textContent = 'All caught up';
            }
        }

        const markAllBtn = document.getElementById('ts_notif_mark_all_btn');
        if (markAllBtn) {
            markAllBtn.classList.toggle('d-none', unreadCount === 0);
        }

        const footer = document.getElementById('ts_notif_footer');
        if (footer) {
            footer.classList.remove('d-none');
        }

        const footerLink = document.getElementById('ts_notif_footer_link');
        if (footerLink) {
            footerLink.classList.remove('d-none');
        }

        const listEl = document.getElementById('ts_notif_list');
        if (!listEl) return;

        if (items.length === 0) {
            renderEmptyState('All caught up!', 'No timesheet notifications yet.');
            return;
        }

        listEl.innerHTML = items.map(item => {
            const id = item.id ?? item.Id ?? 0;
            const isRead = Boolean(item.isRead ?? item.IsRead);
            const isUnread = !isRead;
            const safeUrl = escapeHtml(item.reviewUrl || item.ReviewUrl || '/Timesheet/Supervisor/Report');
            const safeTitle = escapeHtml(item.title || item.Title || item.employeeName || item.EmployeeName || 'Intern');
            const safeMsg = escapeHtml(item.message || item.Message || 'Timesheet waiting for approval');
            const safeTime = escapeHtml(item.relativeTime || item.RelativeTime || item.submittedDate || item.SubmittedDate || 'Just now');

            return `
                <a href="${safeUrl}"
                   class="d-flex flex-stack py-3 px-4 rounded text-decoration-none ts-notif-item ${isUnread ? 'bg-light-danger bg-opacity-50' : ''}"
                   data-notif-id="${escapeHtml(id)}"
                   data-notif-read="${isRead ? '1' : '0'}"
                   style="transition: background-color 0.15s ease;">
                    <div class="d-flex align-items-center me-3">
                        <div class="symbol symbol-35px me-3 flex-shrink-0">
                            <span class="symbol-label" style="background: #FFF1F4; color: #D31145;">
                                <i class="bi bi-calendar-check fs-4"></i>
                            </span>
                        </div>
                        <div class="mb-0">
                            <div class="d-flex align-items-center gap-2">
                                <span class="fs-6 text-gray-800 fw-bold">${safeTitle}</span>
                                ${isUnread ? '<span class="bullet bullet-dot bg-danger h-6px w-6px"></span>' : ''}
                            </div>
                            <div class="text-gray-600 fs-7">${safeMsg}</div>
                        </div>
                    </div>
                    <span class="badge badge-light fs-8 flex-shrink-0">${safeTime}</span>
                </a>
            `;
        }).join('');

        listEl.querySelectorAll('.ts-notif-item').forEach(el => {
            el.addEventListener('click', () => {
                const notifId = parseInt(el.getAttribute('data-notif-id'), 10);
                const wasRead = el.getAttribute('data-notif-read') === '1';
                if (!wasRead && Number.isInteger(notifId) && notifId > 0) {
                    const match = currentNotifications.find(n => (n.id ?? n.Id) === notifId);
                    if (match) match.isRead = true;
                    el.setAttribute('data-notif-read', '1');
                    updateBadge(currentNotifications.filter(n => !(n.isRead ?? n.IsRead ?? false)).length);
                    markNotificationRead(notifId);
                }
            });
        });
    }

    async function loadTimesheetNotifications() {
        const session = window.aiaAuth?.get();
        const user = session?.user || window.aiaAuth?.getUserInfo?.();

        if (!session?.token || !isSupervisorUser(user)) {
            updateBadge(0);
            const countLabel = document.getElementById('ts_notif_count_label');
            if (countLabel) {
                countLabel.textContent = '';
                countLabel.classList.add('d-none');
            }
            const markAllBtn = document.getElementById('ts_notif_mark_all_btn');
            if (markAllBtn) markAllBtn.classList.add('d-none');
            const footer = document.getElementById('ts_notif_footer');
            if (footer) footer.classList.add('d-none');
            const footerLink = document.getElementById('ts_notif_footer_link');
            if (footerLink) footerLink.classList.add('d-none');
            renderEmptyState('No notifications', 'Supervisor approval notifications appear here.');
            return null;
        }

        try {
            const response = await fetch(`${getApiBaseUrl()}/api/timesheet/supervisor/notifications`, {
                method: 'GET',
                cache: 'no-store',
                headers: {
                    'Authorization': `Bearer ${session.token}`
                }
            });

            if (!response.ok) {
                return null;
            }

            const json = await response.json();
            if (!json || json.isError || json.IsError) {
                return null;
            }

            const content = json.content || json.Content || {};
            const notifications = content.notifications || content.Notifications || [];
            const unreadCount = content.unreadCount ?? content.UnreadCount;

            renderNotifications(notifications, unreadCount);
            return content;
        } catch {
            return null;
        }
    }

    function bindHeaderActions() {
        const markAllBtn = document.getElementById('ts_notif_mark_all_btn');
        if (markAllBtn && !markAllBtn.dataset.bound) {
            markAllBtn.dataset.bound = '1';
            markAllBtn.addEventListener('click', async event => {
                event.preventDefault();
                event.stopPropagation();

                currentNotifications = currentNotifications.map(n => ({ ...n, isRead: true }));
                renderNotifications(currentNotifications, 0);
                await markAllNotificationsRead();
            });
        }
    }

    function initTimesheetNotifications() {
        bindHeaderActions();
        loadTimesheetNotifications();

        if (!pollTimerId) {
            pollTimerId = setInterval(() => {
                if (typeof document !== 'undefined' && !document.hidden) {
                    loadTimesheetNotifications();
                }
            }, POLL_INTERVAL_MS);
        }
    }

    if (typeof window !== 'undefined') {
        window.timesheetNotifications = {
            refresh: loadTimesheetNotifications
        };
    }

    if (typeof document !== 'undefined') {
        document.addEventListener('DOMContentLoaded', initTimesheetNotifications);
    }

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = {
            escapeHtml,
            getCurrentUserRole,
            isSupervisorUser,
            renderNotifications,
            loadTimesheetNotifications,
            markNotificationRead,
            markAllNotificationsRead
        };
    }
})();
