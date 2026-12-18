/**
 * AIA Timesheet Excel Export
 * Downloads the server-generated official AIA Excel workbook (.xlsx)
 * from /api/timesheet/report/export.
 */

const EXPORT_MONTHS_LONG = [
    'January', 'February', 'March', 'April', 'May', 'June',
    'July', 'August', 'September', 'October', 'November', 'December'
];

function notifyExportError(message) {
    if (typeof Swal !== 'undefined' && typeof Swal.fire === 'function') {
        Swal.fire('Export Failed', message, 'error');
    } else {
        alert(message);
    }
}

function parseFileNameFromDisposition(disposition, year, month) {
    const fallback = `Timesheet_AIA_${EXPORT_MONTHS_LONG[month - 1] || month}_${year}.xlsx`;
    if (!disposition) return fallback;

    const utf8Match = /filename\*=UTF-8''([^;]+)/i.exec(disposition);
    if (utf8Match && utf8Match[1]) {
        try {
            return decodeURIComponent(utf8Match[1].trim().replace(/^"|"$/g, '')) || fallback;
        } catch {
            // Fall through to standard filename parsing
        }
    }

    const asciiMatch = /filename="?([^";]+)"?/i.exec(disposition);
    if (asciiMatch && asciiMatch[1]) {
        return asciiMatch[1].trim() || fallback;
    }

    return fallback;
}

async function exportTimesheet(year, month, targetEmployeeId = null) {
    const token = window.aiaAuth?.get()?.token || localStorage.getItem('aia_jwt_token');
    if (!token) {
        notifyExportError('Session expired. Please log in again.');
        return;
    }

    const parsedYear = parseInt(year, 10);
    const parsedMonth = parseInt(month, 10);
    if (!Number.isInteger(parsedYear) || !Number.isInteger(parsedMonth) || parsedMonth < 1 || parsedMonth > 12) {
        notifyExportError('Invalid timesheet period.');
        return;
    }

    if (typeof app !== 'undefined' && app.loading) app.loading.show('Generating Excel...');

    try {
        const baseUrl = (window.timesheetApiBaseUrl || 'https://localhost:7089').replace(/\/+$/, '');
        let apiUrl = `${baseUrl}/api/timesheet/report/export?year=${parsedYear}&month=${parsedMonth}`;
        if (targetEmployeeId !== null && targetEmployeeId !== undefined && String(targetEmployeeId).trim() !== '') {
            apiUrl += `&targetEmployeeId=${encodeURIComponent(targetEmployeeId)}`;
        }

        const res = await fetch(apiUrl, {
            method: 'GET',
            headers: { 'Authorization': `Bearer ${token}` }
        });

        if (res.status === 401) {
            window.aiaAuth?.signOut();
            return;
        }

        if (!res.ok) {
            let errorMessage = `Failed to export timesheet (Status: ${res.status}).`;
            try {
                const json = await res.json();
                errorMessage = json?.statusMessage || json?.StatusMessage || json?.message || json?.Message || errorMessage;
            } catch {
                // Ignore non-JSON error body
            }
            notifyExportError(errorMessage);
            return;
        }

        const blob = await res.blob();
        const disposition = res.headers?.get ? res.headers.get('Content-Disposition') : null;
        const fileName = parseFileNameFromDisposition(disposition, parsedYear, parsedMonth);

        const objectUrl = URL.createObjectURL(blob);
        try {
            const link = document.createElement('a');
            link.href = objectUrl;
            link.download = fileName;
            link.style.display = 'none';
            document.body.appendChild(link);
            link.click();
            document.body.removeChild(link);
        } finally {
            setTimeout(() => URL.revokeObjectURL(objectUrl), 1000);
        }
    } catch (err) {
        console.error('Export error:', err);
        notifyExportError('An error occurred during export. Please try again.');
    } finally {
        if (typeof app !== 'undefined' && app.loading) app.loading.hide();
    }
}

if (typeof window !== 'undefined') {
    window.exportTimesheet = exportTimesheet;
}

if (typeof module !== 'undefined' && module.exports) {
    module.exports = { exportTimesheet, parseFileNameFromDisposition };
}
