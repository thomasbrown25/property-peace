import axiosServices from 'utils/axios';

const ROOT = '/api/account-export';

export const accountExportAPI = {
  export: (format) => axiosServices.get(ROOT, { params: { format }, responseType: 'blob' })
};

const fallbackFileNames = {
  csv: 'property-peace-export.zip',
  excel: 'property-peace-export.xlsx',
  json: 'property-peace-export.json'
};

export function downloadAccountExport(response, format) {
  const disposition = response?.headers?.['content-disposition'] || '';
  const encoded = disposition.match(/filename\*=UTF-8''([^;]+)/i)?.[1];
  const plain = disposition.match(/filename="?([^";]+)"?/i)?.[1];
  let fileName = plain || fallbackFileNames[format] || fallbackFileNames.csv;

  if (encoded) {
    try { fileName = decodeURIComponent(encoded); }
    catch { fileName = fallbackFileNames[format] || fallbackFileNames.csv; }
  }

  const url = URL.createObjectURL(response.data);
  const link = document.createElement('a');
  try {
    link.href = url;
    link.download = fileName;
    document.body.appendChild(link);
    link.click();
  } finally {
    link.remove();
    URL.revokeObjectURL(url);
  }
}
