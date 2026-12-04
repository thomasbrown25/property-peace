import axiosServices from 'utils/axios';

const pendingListingCreates = new Map();
const fileCreateTokens = new WeakMap();
let nextFileCreateToken = 0;

const fileCreateToken = (file) => {
  if (file === null || typeof file !== 'object') return String(file);
  let token = fileCreateTokens.get(file);
  if (!token) {
    token = ++nextFileCreateToken;
    fileCreateTokens.set(file, token);
  }
  return token;
};

const listingCreateRequestKey = (listingData = {}, imageFiles = []) => JSON.stringify({
  listing: Object.keys(listingData)
    .sort()
    .map((key) => [key, listingData[key]]),
  files: Array.from(imageFiles || []).map(fileCreateToken)
});

const listingApi = {
  getListings: async () => {
    const response = await axiosServices.get('/api/listing');
    return response.data;
  },

  getListingById: async (id) => {
    const response = await axiosServices.get(`/api/listing/${id}`);
    return response.data;
  },

  getPublicListing: async (listingNumber) => {
    const response = await axiosServices.get(`/api/listing/public/${listingNumber}`);
    return response.data;
  },

  getListingsByPropertyId: async (propertyId) => {
    const response = await axiosServices.get(`/api/listing/property/${propertyId}`);
    return response.data;
  },

  isUnitListed: async (unitId) => {
    const response = await axiosServices.get(`/api/listing/unit/${unitId}/is-listed`);
    return response.data;
  },

  createListing: (listingData, imageFiles = []) => {
    const files = Array.from(imageFiles || []);
    const requestKey = listingCreateRequestKey(listingData, files);
    const pending = pendingListingCreates.get(requestKey);
    if (pending) return pending;

    const request = (async () => {
      const formData = new FormData();

      Object.keys(listingData).forEach(key => {
        const value = listingData[key];
        if (value === null || value === undefined) return;
        if (Array.isArray(value)) {
          value.forEach((item, index) => formData.append(`${key}[${index}]`, item));
          return;
        }
        formData.append(key, value);
      });

      files.forEach((file) => formData.append('files', file));

      // Do not set Content-Type: let the client set multipart/form-data with boundary.
      const response = await axiosServices.post('/api/listing', formData);
      return response.data;
    })();

    pendingListingCreates.set(requestKey, request);
    request.finally(() => pendingListingCreates.delete(requestKey)).catch(() => {});
    return request;
  },

  updateListing: async (id, listingData) => {
    const response = await axiosServices.put(`/api/listing/${id}`, listingData);
    return response.data;
  },

  publishListing: async (id) => {
    const response = await axiosServices.post(`/api/listing/${id}/publish`);
    return response.data;
  },

  deleteListing: async (id) => {
    const response = await axiosServices.delete(`/api/listing/${id}`);
    return response.data;
  },

  uploadListingImages: async (listingId, files) => {
    const formData = new FormData();
    files.forEach((file) => {
      formData.append('files', file);
    });
    // Do not set Content-Type: let the client set multipart/form-data with boundary
    const response = await axiosServices.post(`/api/listingimage/${listingId}`, formData);
    return response.data;
  },

  getListingImages: async (listingId) => {
    const response = await axiosServices.get(`/api/listingimage/${listingId}`);
    return response.data;
  },

  deleteListingImage: async (id) => {
    const response = await axiosServices.delete(`/api/listingimage/${id}`);
    return response.data;
  },

  setCoverPhoto: async (id, listingId) => {
    const response = await axiosServices.put(`/api/listingimage/${id}/set-cover?listingId=${listingId}`);
    return response.data;
  },
  reorderListingImages: async (listingId, imageIds) => {
    const response = await axiosServices.put(`/api/listingimage/${listingId}/order`, { imageIds });
    return response.data;
  },
};

export default listingApi;
