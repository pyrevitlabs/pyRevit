using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace PyRevitTools.Scene3d {
    /// <summary>
    /// Accumulates triangles and edge segments in scene-relative coordinates and packs them for the page.
    /// </summary>
    /// <remarks>
    /// Every point is transformed by the optional link transform, then reduced by the scene origin in double
    /// precision and stored as a 32-bit float, so the page can upload the buffers as they are.
    /// The budget caps <see cref="PointCount"/>, which counts mesh vertices and edge endpoints alike.
    /// An operation that would exceed it returns false and leaves the builder unchanged.
    /// Compiled against the Revit 2021 API and loaded unchanged by every supported Revit year.
    /// </remarks>
    public sealed class MeshBuilder {
        /// <summary>
        /// Version of this class's contract. <c>scene3d/native.py</c> refuses a DLL that reports another value.
        /// </summary>
        public const int ApiVersion = 1;

        private readonly double _originX;
        private readonly double _originY;
        private readonly double _originZ;
        private readonly int _budget;
        private readonly Transform _transform;
        private float[] _positions = new float[256];
        private int _positionCount;
        private uint[] _indices = new uint[256];
        private int _indexCount;
        private float[] _edges = new float[256];
        private int _edgeCount;

        /// <summary>
        /// Creates an empty builder.
        /// </summary>
        /// <param name="origin">Scene origin subtracted from every point.</param>
        /// <param name="budget">Cap for <see cref="PointCount"/>.</param>
        /// <param name="transform">Applied to every point before the origin is subtracted, or null.</param>
        public MeshBuilder(XYZ origin, int budget, Transform transform) {
            _originX = origin.X;
            _originY = origin.Y;
            _originZ = origin.Z;
            _budget = budget;
            _transform = transform;
        }

        /// <summary>Number of mesh vertices added so far.</summary>
        public int VertexCount => _positionCount / 3;

        /// <summary>Mesh vertices plus edge endpoints, the quantity the budget limits.</summary>
        public int PointCount => _positionCount / 3 + _edgeCount / 3;

        /// <summary>True once at least one triangle was added.</summary>
        public bool HasTriangles => _indexCount > 0;

        /// <summary>True once at least one edge segment was added.</summary>
        public bool HasEdges => _edgeCount > 0;

        /// <summary>Adds the vertices and triangles of a mesh.</summary>
        /// <returns>False, adding nothing, when the whole mesh does not fit the budget.</returns>
        public bool AddMesh(Mesh mesh) {
            IList<XYZ> vertices = mesh.Vertices;
            int count = vertices.Count;
            if (PointCount + count > _budget) {
                return false;
            }
            uint first = (uint)VertexCount;
            for (int i = 0; i < count; i++) {
                Append(ref _positions, ref _positionCount, vertices[i]);
            }
            int triangles = mesh.NumTriangles;
            for (int i = 0; i < triangles; i++) {
                MeshTriangle triangle = mesh.get_Triangle(i);
                AppendIndex(first + triangle.get_Index(0));
                AppendIndex(first + triangle.get_Index(1));
                AppendIndex(first + triangle.get_Index(2));
            }
            return true;
        }

        /// <summary>Adds consecutive points as edge segments.</summary>
        /// <returns>False, adding nothing, when the segments do not fit the budget.</returns>
        public bool AddPolyline(IList<XYZ> points) {
            int segments = Math.Max(points.Count - 1, 0);
            if (PointCount + 2 * segments > _budget) {
                return false;
            }
            for (int i = 0; i < segments; i++) {
                Append(ref _edges, ref _edgeCount, points[i]);
                Append(ref _edges, ref _edgeCount, points[i + 1]);
            }
            return true;
        }

        /// <summary>Adds one edge segment.</summary>
        /// <returns>False, adding nothing, when it does not fit the budget.</returns>
        public bool AddSegment(XYZ start, XYZ end) {
            if (PointCount + 2 > _budget) {
                return false;
            }
            Append(ref _edges, ref _edgeCount, start);
            Append(ref _edges, ref _edgeCount, end);
            return true;
        }

        /// <summary>Adds one mesh vertex.</summary>
        /// <returns>False, adding nothing, when it does not fit the budget.</returns>
        public bool AddVertex(XYZ point) {
            if (PointCount + 1 > _budget) {
                return false;
            }
            Append(ref _positions, ref _positionCount, point);
            return true;
        }

        /// <summary>Adds one triangle by the indices of vertices added before.</summary>
        public void AddTriangle(int a, int b, int c) {
            AppendIndex((uint)a);
            AppendIndex((uint)b);
            AppendIndex((uint)c);
        }

        /// <summary>Returns the vertex positions as base64 of little-endian Float32 triples.</summary>
        public string PackPositions() {
            return Pack(_positions, _positionCount);
        }

        /// <summary>Returns the triangle indices as base64 of little-endian Uint32 values.</summary>
        public string PackIndices() {
            return Pack(_indices, _indexCount);
        }

        /// <summary>Returns the edge endpoints as base64 of little-endian Float32 triples.</summary>
        public string PackEdges() {
            return Pack(_edges, _edgeCount);
        }

        private static string Pack(Array values, int count) {
            var bytes = new byte[count * 4];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            return Convert.ToBase64String(bytes);
        }

        private void Append(ref float[] buffer, ref int count, XYZ point) {
            if (_transform != null) {
                point = _transform.OfPoint(point);
            }
            if (count + 3 > buffer.Length) {
                Array.Resize(ref buffer, buffer.Length * 2);
            }
            buffer[count] = (float)(point.X - _originX);
            buffer[count + 1] = (float)(point.Y - _originY);
            buffer[count + 2] = (float)(point.Z - _originZ);
            count += 3;
        }

        private void AppendIndex(uint index) {
            if (_indexCount == _indices.Length) {
                Array.Resize(ref _indices, _indices.Length * 2);
            }
            _indices[_indexCount++] = index;
        }
    }
}
